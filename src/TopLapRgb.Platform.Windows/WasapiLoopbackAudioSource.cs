using System.Runtime.InteropServices;
using TopLapRgb.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace TopLapRgb.Platform.Windows;

public static class SpectrumAnalyzer
{
    public const int BandCount = 16;
    public const int FftSize = 2048;
    private const float MinHz = 55f;
    private const float MaxHz = 8000f;

    private static readonly float[] Window = BuildWindow();

    private static float[] BuildWindow()
    {
        var w = new float[FftSize];
        for (int i = 0; i < FftSize; i++)
            w[i] = 0.5f - 0.5f * MathF.Cos(2f * MathF.PI * i / (FftSize - 1));
        return w;
    }

    public static void ComputeBands(ReadOnlySpan<float> samples, int sampleRate, Span<float> bands)
    {
        bands.Clear();
        if (sampleRate <= 0 || samples.Length == 0) return;
        Span<float> re = stackalloc float[FftSize];
        Span<float> im = stackalloc float[FftSize];
        int copy = Math.Min(samples.Length, FftSize);
        int offset = FftSize - copy;
        for (int i = 0; i < copy; i++)
            re[offset + i] = samples[samples.Length - copy + i] * Window[offset + i];
        Fft(re, im);

        int maxBand = Math.Min(bands.Length, BandCount);
        float nyquist = sampleRate * 0.5f;
        float high = MathF.Min(MaxHz, nyquist * 0.92f);
        if (high <= MinHz || maxBand <= 0) return;
        float ratio = high / MinHz;
        float denom = Math.Max(1, maxBand - 1);
        for (int b = 0; b < maxBand; b++)
        {
            float y0 = MathF.Pow(b / (float)maxBand, 0.94f);
            float y1 = MathF.Pow((b + 1) / (float)maxBand, 0.94f);
            float f0 = MinHz * MathF.Pow(ratio, y0);
            float f1 = MinHz * MathF.Pow(ratio, y1);
            int bin0 = Math.Clamp((int)(f0 / nyquist * (FftSize / 2)), 1, FftSize / 2 - 1);
            int bin1 = Math.Clamp((int)MathF.Ceiling(f1 / nyquist * (FftSize / 2)), bin0, FftSize / 2 - 1);
            float peak = 0f;
            for (int bin = bin0; bin <= bin1; bin++)
            {
                float mag = MathF.Sqrt(re[bin] * re[bin] + im[bin] * im[bin]) / 1024f;
                if (mag > peak) peak = mag;
            }
            float db = 20f * MathF.Log10(peak + 1e-9f);
            float t = b / denom;
            float val = (db + 10f * MathF.Pow(t, 1.15f) + 52f) / 46f;
            bands[b] = MathF.Pow(Math.Clamp(val, 0f, 1f), 1.12f);
        }
    }

    private static void Fft(Span<float> re, Span<float> im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            float ang = -2f * MathF.PI / len;
            float wRe = MathF.Cos(ang), wIm = MathF.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                float curRe = 1f, curIm = 0f;
                int half = len >> 1;
                for (int k = 0; k < half; k++)
                {
                    int a = i + k, b = a + half;
                    float tr = re[b] * curRe - im[b] * curIm;
                    float ti = re[b] * curIm + im[b] * curRe;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                    float nextRe = curRe * wRe - curIm * wIm;
                    curIm = curRe * wIm + curIm * wRe;
                    curRe = nextRe;
                }
            }
        }
    }
}

public readonly record struct LoopbackAudioFormat(int SampleRate, int Channels, int BitsPerSample, bool IsFloat)
{
    public override string ToString() => $"{(IsFloat ? "IeeeFloat" : "Pcm")} {BitsPerSample}bit {SampleRate}Hz {Channels}ch";
}

internal sealed class LoopbackAudioDataEventArgs(byte[] buffer, int bytesRecorded) : EventArgs
{
    public byte[] Buffer { get; } = buffer;
    public int BytesRecorded { get; } = bytesRecorded;
}

internal interface ILoopbackCaptureDevice : IDisposable
{
    string DeviceId { get; }
    LoopbackAudioFormat Format { get; }
    event EventHandler<LoopbackAudioDataEventArgs>? DataAvailable;
    void StartRecording();
    void StopRecording();
}

internal interface ILoopbackCaptureFactory : IDisposable
{
    string GetDefaultDeviceId();
    LoopbackAudioFormat ReadDefaultFormat();
    ILoopbackCaptureDevice CreateDefault();
}

internal sealed unsafe class WasapiLoopbackCaptureFactory : ILoopbackCaptureFactory
{
    private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    public string GetDefaultDeviceId()
    {
        IMMDeviceEnumerator* enumerator = null;
        IMMDevice* device = null;
        try
        {
            CreateEnumerator(&enumerator);
            enumerator->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, &device);
            if (device == null) throw new InvalidOperationException("未找到默认音频输出设备");
            return ReadDeviceId(device);
        }
        finally
        {
            if (device != null) device->Release();
            if (enumerator != null) enumerator->Release();
        }
    }

    // 只读取默认输出设备的混音格式，不创建环回客户端也不调用 Initialize。
    public LoopbackAudioFormat ReadDefaultFormat()
    {
        IMMDeviceEnumerator* enumerator = null;
        IMMDevice* device = null;
        IAudioClient* audioClient = null;
        WAVEFORMATEX* mixFormat = null;
        try
        {
            CreateEnumerator(&enumerator);
            enumerator->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, &device);
            if (device == null) throw new InvalidOperationException("未找到默认音频输出设备");
            Guid audioClientIid = typeof(IAudioClient).GUID;
            void* rawClient = null;
            device->Activate(&audioClientIid, CLSCTX.CLSCTX_ALL, null, &rawClient);
            if (rawClient == null) throw new InvalidOperationException("激活音频客户端返回空接口");
            audioClient = (IAudioClient*)rawClient;
            audioClient->GetMixFormat(&mixFormat);
            return WasapiLoopbackCaptureDevice.ReadFormat(mixFormat);
        }
        finally
        {
            if (mixFormat != null) PInvoke.CoTaskMemFree(mixFormat);
            if (audioClient != null) audioClient->Release();
            if (device != null) device->Release();
            if (enumerator != null) enumerator->Release();
        }
    }

    public ILoopbackCaptureDevice CreateDefault()
    {
        IMMDeviceEnumerator* enumerator = null;
        IMMDevice* device = null;
        try
        {
            CreateEnumerator(&enumerator);
            enumerator->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, &device);
            if (device == null) throw new InvalidOperationException("未找到默认音频输出设备");
            string id = ReadDeviceId(device);
            var capture = WasapiLoopbackCaptureDevice.Create(device, id);
            device = null;
            return capture;
        }
        finally
        {
            if (device != null) device->Release();
            if (enumerator != null) enumerator->Release();
        }
    }

    public void Dispose()
    {
    }

    private static void CreateEnumerator(IMMDeviceEnumerator** enumerator)
    {
        HRESULT hr = PInvoke.CoCreateInstance(ClsidMmDeviceEnumerator, null, CLSCTX.CLSCTX_INPROC_SERVER, out IMMDeviceEnumerator* created);
        hr.ThrowOnFailure();
        *enumerator = created;
    }

    private static string ReadDeviceId(IMMDevice* device)
    {
        PWSTR id;
        device->GetId(&id);
        try
        {
            if (id.Value == null) throw new InvalidOperationException("音频设备标识为空");
            return new string(id.Value);
        }
        finally
        {
            PInvoke.CoTaskMemFree(id.Value);
        }
    }
}

internal sealed unsafe class WasapiLoopbackCaptureDevice : ILoopbackCaptureDevice
{
    private const uint StreamFlagsLoopback = 0x00020000;
    private const uint BufferFlagsSilent = 0x2;
    private const long BufferDuration = 10_000_000; // 100ms
    private const ushort WaveFormatPcm = 1;
    private const ushort WaveFormatIeeeFloat = 3;
    private const ushort WaveTagExtensible = 0xFFFE;
    private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00AA00389B71");
    private static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00AA00389B71");

    private readonly object _gate = new();
    private IAudioClient* _audioClient;
    private IAudioCaptureClient* _captureClient;
    private readonly int _frameBytes;
    private volatile bool _running;
    private Thread? _thread;
    private byte[] _readBuffer = [];

    private WasapiLoopbackCaptureDevice(IAudioClient* audioClient, IAudioCaptureClient* captureClient, string deviceId, LoopbackAudioFormat format)
    {
        _audioClient = audioClient;
        _captureClient = captureClient;
        DeviceId = deviceId;
        Format = format;
        _frameBytes = format.Channels * (format.BitsPerSample / 8);
    }

    public string DeviceId { get; }
    public LoopbackAudioFormat Format { get; }
    public event EventHandler<LoopbackAudioDataEventArgs>? DataAvailable;

    internal static WasapiLoopbackCaptureDevice Create(IMMDevice* device, string deviceId)
    {
        IAudioClient* audioClient = null;
        IAudioCaptureClient* captureClient = null;
        WAVEFORMATEX* mixFormat = null;
        try
        {
            Guid audioClientIid = typeof(IAudioClient).GUID;
            void* rawClient = null;
            device->Activate(&audioClientIid, CLSCTX.CLSCTX_ALL, null, &rawClient);
            if (rawClient == null) throw new InvalidOperationException("激活音频客户端返回空接口");
            audioClient = (IAudioClient*)rawClient;
            audioClient->GetMixFormat(&mixFormat);
            var format = ReadFormat(mixFormat);
            audioClient->Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, StreamFlagsLoopback, BufferDuration, 0, mixFormat, null);
            Guid captureClientIid = typeof(IAudioCaptureClient).GUID;
            void* rawCapture = null;
            audioClient->GetService(&captureClientIid, &rawCapture);
            if (rawCapture == null) throw new InvalidOperationException("获取音频捕获客户端返回空接口");
            captureClient = (IAudioCaptureClient*)rawCapture;
            return new WasapiLoopbackCaptureDevice(audioClient, captureClient, deviceId, format);
        }
        catch
        {
            if (captureClient != null) captureClient->Release();
            if (audioClient != null) audioClient->Release();
            throw;
        }
        finally
        {
            if (mixFormat != null) PInvoke.CoTaskMemFree(mixFormat);
        }
    }

    internal static LoopbackAudioFormat ReadFormat(WAVEFORMATEX* format)
    {
        if (format == null) throw new InvalidOperationException("混音格式为空");
        int sampleRate = (int)format->nSamplesPerSec;
        int channels = format->nChannels;
        int bits = format->wBitsPerSample;
        bool isFloat;
        if (format->wFormatTag == WaveTagExtensible)
        {
            if (format->cbSize < 22) throw new InvalidOperationException("WAVEFORMATEXTENSIBLE 扩展区长度不足");
            var ext = (WaveFormatExtensible*)format;
            if (ext->SubFormat == SubtypeIeeeFloat) isFloat = true;
            else if (ext->SubFormat == SubtypePcm) isFloat = false;
            else throw new InvalidOperationException("不支持的音频子格式 " + ext->SubFormat);
        }
        else if (format->wFormatTag == WaveFormatIeeeFloat)
        {
            isFloat = true;
        }
        else if (format->wFormatTag == WaveFormatPcm)
        {
            isFloat = false;
        }
        else
        {
            throw new InvalidOperationException($"不支持的音频格式标签 0x{format->wFormatTag:X4}");
        }
        if (channels <= 0 || sampleRate <= 0 || format->nBlockAlign <= 0)
            throw new InvalidOperationException("混音格式参数无效");
        if (!((isFloat && bits == 32) || (!isFloat && bits == 16)))
            throw new InvalidOperationException($"不支持的环回采样格式：{(isFloat ? "IeeeFloat" : "Pcm")} {bits}bit {sampleRate}Hz");
        return new LoopbackAudioFormat(sampleRate, channels, bits, isFloat);
    }

    public void StartRecording()
    {
        lock (_gate)
        {
            if (_running || _audioClient == null) return;
            try { _audioClient->Start(); }
            catch { return; }
            _running = true;
            _thread = new Thread(CaptureLoop)
            {
                IsBackground = true,
                Name = "WasapiLoopbackCapture",
            };
            _thread.Start();
        }
    }

    public void StopRecording()
    {
        _ = StopRecordingCore();
        lock (_gate)
        {
            if (_audioClient != null)
            {
                try { _audioClient->Stop(); }
                catch { }
            }
        }
    }

    private bool StopRecordingCore()
    {
        Thread? thread;
        lock (_gate)
        {
            _running = false;
            thread = _thread;
            _thread = null;
        }
        if (thread == null || thread == Thread.CurrentThread) return true;
        return thread.Join(2000);
    }

    private void CaptureLoop()
    {
        var capture = _captureClient;
        if (capture == null) return;
        while (_running)
        {
            bool readAny = false;
            try
            {
                uint next;
                capture->GetNextPacketSize(&next);
                while (next > 0)
                {
                    byte* data;
                    uint frames;
                    uint flags;
                    capture->GetBuffer(&data, &frames, &flags, null, null);
                    try
                    {
                        if (frames > 0)
                        {
                            long byteCount = (long)frames * _frameBytes;
                            if (byteCount <= 0) continue;
                            int bytes = byteCount > int.MaxValue ? int.MaxValue : (int)byteCount;
                            if (_readBuffer.Length < bytes) _readBuffer = new byte[bytes];
                            if ((flags & BufferFlagsSilent) != 0)
                                Array.Clear(_readBuffer, 0, bytes);
                            else
                                Marshal.Copy((IntPtr)data, _readBuffer, 0, bytes);
                            DataAvailable?.Invoke(this, new LoopbackAudioDataEventArgs(_readBuffer, bytes));
                            readAny = true;
                        }
                    }
                    finally
                    {
                        capture->ReleaseBuffer(frames);
                    }
                    capture->GetNextPacketSize(&next);
                }
            }
            catch
            {
                _running = false;
                break;
            }
            if (!readAny) Thread.Sleep(10);
        }
    }

    public void Dispose()
    {
        bool exited = StopRecordingCore();
        lock (_gate)
        {
            if (_audioClient != null)
            {
                try { _audioClient->Stop(); }
                catch { }
            }
            if (!exited) return; // 采集线程未退出时不释放其仍在使用的 COM 指针
            if (_captureClient != null)
            {
                _captureClient->Release();
                _captureClient = null;
            }
            if (_audioClient != null)
            {
                _audioClient->Release();
                _audioClient = null;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormatExtensible
    {
        public WAVEFORMATEX Format;
        public ushort ValidBitsPerSample;
        public uint ChannelMask;
        public Guid SubFormat;
    }
}

public sealed class WasapiLoopbackAudioSource : IAudioSpectrumSource, IAudioCaptureControl, IFrameVersionSource, IDisposable
{
    private const int DeviceCheckIntervalMs = 3000;

    private readonly ILoopbackCaptureFactory _factory;
    private readonly int _deviceCheckIntervalMs;
    private readonly object _sync = new(); // 频段缓冲交换
    private readonly object _captureGate = new(); // capture 生命周期、目标状态与后台 worker 调度（回调线程不获取）
    private readonly float[] _ring = new float[SpectrumAnalyzer.FftSize];
    private readonly float[] _linear = new float[SpectrumAnalyzer.FftSize];
    private readonly float[][] _bandBuffers = [new float[SpectrumAnalyzer.BandCount], new float[SpectrumAnalyzer.BandCount]];
    private ILoopbackCaptureDevice? _capture;
    private string _deviceId = "";
    private long _generation;
    private long _version;
    private bool _wanted;
    private bool _checkDevice;
    private Thread? _worker;
    private int _ringWrite;
    private int _ringCount;
    private int _front = 1;
    private int _sampleRate;
    private int _channels;
    private bool _isFloat;
    private int _bytesPerSample;
    private long _nextDeviceCheckMs;
    private volatile bool _recording;
    private volatile bool _disposed;

    internal WasapiLoopbackAudioSource(ILoopbackCaptureFactory factory, ILoopbackCaptureDevice? capture, int deviceCheckIntervalMs = DeviceCheckIntervalMs)
    {
        _factory = factory;
        _deviceCheckIntervalMs = deviceCheckIntervalMs;
        if (capture != null) AttachCaptureLocked(capture, started: false);
    }

    public int BandCount => SpectrumAnalyzer.BandCount;
    public bool IsRecording => _recording;
    public long Version => Volatile.Read(ref _version);
    public bool HasVersion => true;

    // 启动时只验证默认输出设备与混音格式，不创建采集客户端也不启动采集线程。
    public static bool TryCreate(out WasapiLoopbackAudioSource? source, out string? error)
    {
        source = null;
        error = null;
        WasapiLoopbackCaptureFactory? factory = null;
        try
        {
            factory = new WasapiLoopbackCaptureFactory();
            var format = factory.ReadDefaultFormat();
            if (!IsSupportedFormat(format))
            {
                error = $"不支持的环回采样格式：{format}";
                factory.Dispose();
                return false;
            }
            source = new WasapiLoopbackAudioSource(factory, null, DeviceCheckIntervalMs);
            factory = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            factory?.Dispose();
            return false;
        }
    }

    private static bool IsSupportedFormat(LoopbackAudioFormat format) =>
        (format.IsFloat && format.BitsPerSample == 32 || !format.IsFloat && format.BitsPerSample == 16)
        && format.Channels > 0 && format.SampleRate > 0;

    // 只更新目标状态并唤醒后台 worker，创建与 Start 都不在调用线程上执行。
    public void StartRecording()
    {
        lock (_captureGate)
        {
            if (_disposed || _wanted) return;
            _wanted = true;
            _generation++;
            _nextDeviceCheckMs = Environment.TickCount64 + _deviceCheckIntervalMs;
            if (_worker == null)
            {
                _worker = new Thread(WorkerLoop)
                {
                    IsBackground = true,
                    Name = "WasapiLoopbackAudioSource",
                };
                _worker.Start();
            }
            Monitor.PulseAll(_captureGate);
        }
    }

    public void StopRecording()
    {
        lock (_captureGate)
        {
            if (_disposed) return;
            _wanted = false;
            _generation++;
            _checkDevice = false;
            DetachCaptureLocked();
            Monitor.PulseAll(_captureGate);
        }
    }

    public void ReadSpectrum(Span<float> bands)
    {
        RequestDeviceCheck();
        lock (_sync)
        {
            var front = _bandBuffers[_front];
            int n = Math.Min(bands.Length, front.Length);
            front.AsSpan(0, n).CopyTo(bands);
            if (bands.Length > n) bands[n..].Clear();
        }
    }

    // 渲染线程只负责按间隔通知后台检查默认设备，不做 COM 调用。
    private void RequestDeviceCheck()
    {
        if (_disposed || !_recording) return;
        long now = Environment.TickCount64;
        if (now < Volatile.Read(ref _nextDeviceCheckMs)) return;
        lock (_captureGate)
        {
            if (_disposed || !_recording || _checkDevice) return;
            if (now < _nextDeviceCheckMs) return;
            _nextDeviceCheckMs = now + _deviceCheckIntervalMs;
            _checkDevice = true;
            Monitor.PulseAll(_captureGate);
        }
    }

    private void WorkerLoop()
    {
        while (true)
        {
            bool checkDevice;
            long generation;
            lock (_captureGate)
            {
                while (!_disposed && !(_wanted && (!_recording || _checkDevice)))
                    Monitor.Wait(_captureGate);
                if (_disposed) break;
                checkDevice = _recording && _checkDevice;
                _checkDevice = false;
                generation = _generation;
            }

            if (checkDevice)
            {
                string? currentId = null;
                try { currentId = _factory.GetDefaultDeviceId(); }
                catch { }
                if (currentId == null) continue;
                ILoopbackCaptureDevice? old = null;
                lock (_captureGate)
                {
                    if (_disposed || !_wanted || !_recording) continue;
                    if (currentId == _deviceId) continue;
                    old = _capture;
                    _capture = null;
                    _recording = false;
                    _deviceId = "";
                    _generation++;
                    generation = _generation;
                }
                DiscardCapture(old);
                ResetBuffers();
                continue;
            }

            ILoopbackCaptureDevice? candidate = null;
            lock (_captureGate)
            {
                if (_disposed || !_wanted || _recording || _generation != generation) continue;
                if (_capture != null)
                {
                    candidate = _capture;
                    _capture = null;
                    _deviceId = "";
                }
            }
            StartCandidate(candidate, generation);
        }
        _factory.Dispose();
    }

    private void StartCandidate(ILoopbackCaptureDevice? candidate, long generation)
    {
        string? defaultId = null;
        try { defaultId = _factory.GetDefaultDeviceId(); }
        catch { }

        if (candidate != null && defaultId != null && defaultId != candidate.DeviceId)
        {
            DiscardCapture(candidate);
            candidate = null;
        }
        if (candidate == null)
        {
            try { candidate = _factory.CreateDefault(); }
            catch
            {
                MarkStartFailed(generation);
                return;
            }
        }
        if (!IsSupportedFormat(candidate.Format))
        {
            DiscardCapture(candidate);
            MarkStartFailed(generation);
            return;
        }

        candidate.DataAvailable -= OnDataAvailable;
        try { candidate.StartRecording(); }
        catch
        {
            DiscardCapture(candidate);
            MarkStartFailed(generation);
            return;
        }

        bool attached = false;
        lock (_captureGate)
        {
            if (!_disposed && _wanted && _generation == generation && _capture == null)
            {
                AttachCaptureLocked(candidate, started: true);
                attached = true;
            }
        }
        if (!attached) DiscardCapture(candidate);
    }

    private void MarkStartFailed(long generation)
    {
        lock (_captureGate)
        {
            if (_generation == generation && !_disposed) _wanted = false;
        }
    }

    private void AttachCaptureLocked(ILoopbackCaptureDevice capture, bool started)
    {
        var format = capture.Format;
        _capture = capture;
        _deviceId = capture.DeviceId;
        _sampleRate = format.SampleRate;
        _channels = format.Channels;
        _isFloat = format.IsFloat && format.BitsPerSample == 32;
        _bytesPerSample = format.BitsPerSample / 8;
        ResetBuffers();
        capture.DataAvailable += OnDataAvailable;
        if (started) _recording = true;
    }

    private void DetachCaptureLocked()
    {
        _recording = false;
        var capture = _capture;
        _capture = null;
        _deviceId = "";
        DiscardCapture(capture);
        ResetBuffers();
    }

    private void DiscardCapture(ILoopbackCaptureDevice? capture)
    {
        if (capture == null) return;
        capture.DataAvailable -= OnDataAvailable;
        try { capture.StopRecording(); }
        catch { }
        try { capture.Dispose(); }
        catch { }
    }

    private void ResetBuffers()
    {
        lock (_sync)
        {
            Array.Clear(_ring);
            Array.Clear(_bandBuffers[0]);
            Array.Clear(_bandBuffers[1]);
            _ringWrite = 0;
            _ringCount = 0;
            _front = 1;
            Interlocked.Increment(ref _version);
        }
    }

    private void OnDataAvailable(object? sender, LoopbackAudioDataEventArgs e)
    {
        if (_disposed || !_recording || e.BytesRecorded <= 0) return;
        int frameBytes = _bytesPerSample * _channels;
        if (frameBytes <= 0) return;
        lock (_sync)
        {
            int offset = 0;
            int bytes = e.BytesRecorded;
            while (offset + frameBytes <= bytes)
            {
                float sum = 0f;
                for (int ch = 0; ch < _channels; ch++)
                {
                    int pos = offset + ch * _bytesPerSample;
                    float sample = _isFloat
                        ? BitConverter.ToSingle(e.Buffer, pos)
                        : BitConverter.ToInt16(e.Buffer, pos) / 32768f;
                    sum += sample;
                }
                _ring[_ringWrite] = sum / _channels;
                _ringWrite = (_ringWrite + 1) % _ring.Length;
                if (_ringCount < _ring.Length) _ringCount++;
                offset += frameBytes;
            }
            if (_ringCount < 256) return;
            int count = Math.Min(_ringCount, _ring.Length);
            int start = (_ringWrite - count + _ring.Length) % _ring.Length;
            int pad = _ring.Length - count;
            _linear.AsSpan(0, pad).Clear();
            for (int i = 0; i < count; i++)
                _linear[pad + i] = _ring[(start + i) % _ring.Length];
            var next = _bandBuffers[_front ^ 1];
            SpectrumAnalyzer.ComputeBands(_linear, _sampleRate, next);
            bool changed = !SpectrumEqual(next, _bandBuffers[_front]);
            _front ^= 1;
            if (changed) Interlocked.Increment(ref _version);
        }
    }

    private static bool SpectrumEqual(float[] a, float[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++)
            if (MathF.Abs(a[i] - b[i]) > 1e-4f) return false;
        return true;
    }

    public void Dispose()
    {
        ILoopbackCaptureDevice? capture;
        bool disposeFactory;
        lock (_captureGate)
        {
            if (_disposed) return;
            _disposed = true;
            _wanted = false;
            _checkDevice = false;
            _generation++;
            capture = _capture;
            _capture = null;
            _recording = false;
            _deviceId = "";
            // worker 仍在创建/启动候选 capture 时由它退出前释放 factory，避免 use-after-dispose。
            disposeFactory = _worker == null;
            Monitor.PulseAll(_captureGate);
        }
        DiscardCapture(capture);
        ResetBuffers();
        if (disposeFactory) _factory.Dispose();
    }
}
