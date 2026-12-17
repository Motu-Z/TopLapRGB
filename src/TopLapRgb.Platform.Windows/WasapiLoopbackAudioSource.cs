using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

public static class SpectrumAnalyzer
{
    public const int BandCount = 16;
    public const int FftSize = 2048;
    private const float MinHz = 40f;
    private const float MaxHz = 16000f;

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
        float high = MathF.Min(MaxHz, nyquist);
        float ratio = high / MinHz;
        for (int b = 0; b < maxBand; b++)
        {
            float f0 = MinHz * MathF.Pow(ratio, b / (float)maxBand);
            float f1 = MinHz * MathF.Pow(ratio, (b + 1) / (float)maxBand);
            int bin0 = Math.Clamp((int)(f0 / nyquist * (FftSize / 2)), 1, FftSize / 2 - 1);
            int bin1 = Math.Clamp((int)MathF.Ceiling(f1 / nyquist * (FftSize / 2)), bin0, FftSize / 2 - 1);
            float power = 0f;
            for (int bin = bin0; bin <= bin1; bin++)
                power += re[bin] * re[bin] + im[bin] * im[bin];
            float mag = MathF.Sqrt(power) * 4f / FftSize;
            bands[b] = Math.Clamp(mag, 0f, 1f);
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

public sealed class WasapiLoopbackAudioSource : IAudioSpectrumSource, IDisposable
{
    private readonly NAudio.Wave.WasapiLoopbackCapture _capture;
    private readonly object _sync = new();
    private readonly float[] _ring = new float[SpectrumAnalyzer.FftSize];
    private readonly float[] _linear = new float[SpectrumAnalyzer.FftSize];
    private readonly float[][] _bandBuffers = [new float[SpectrumAnalyzer.BandCount], new float[SpectrumAnalyzer.BandCount]];
    private int _ringWrite;
    private int _ringCount;
    private int _front = 1;
    private readonly int _sampleRate;
    private readonly int _channels;
    private readonly bool _isFloat;
    private readonly int _bytesPerSample;
    private volatile bool _disposed;

    private WasapiLoopbackAudioSource(NAudio.Wave.WasapiLoopbackCapture capture)
    {
        _capture = capture;
        _sampleRate = capture.WaveFormat.SampleRate;
        _channels = capture.WaveFormat.Channels;
        _isFloat = capture.WaveFormat.Encoding == NAudio.Wave.WaveFormatEncoding.IeeeFloat && capture.WaveFormat.BitsPerSample == 32;
        _bytesPerSample = capture.WaveFormat.BitsPerSample / 8;
        _capture.DataAvailable += OnDataAvailable;
    }

    public int BandCount => SpectrumAnalyzer.BandCount;

    public static bool TryCreate(out WasapiLoopbackAudioSource? source, out string? error)
    {
        source = null;
        error = null;
        try
        {
            using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            var device = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
            var capture = new NAudio.Wave.WasapiLoopbackCapture(device);
            var format = capture.WaveFormat;
            bool supported = format.Encoding == NAudio.Wave.WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32
                || format.Encoding == NAudio.Wave.WaveFormatEncoding.Pcm && format.BitsPerSample == 16;
            if (!supported || format.Channels <= 0 || format.SampleRate <= 0)
            {
                error = $"不支持的环回采样格式：{format.Encoding} {format.BitsPerSample}bit {format.SampleRate}Hz";
                capture.Dispose();
                return false;
            }
            source = new WasapiLoopbackAudioSource(capture);
            capture.StartRecording();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void ReadSpectrum(Span<float> bands)
    {
        lock (_sync)
        {
            var front = _bandBuffers[_front];
            int n = Math.Min(bands.Length, front.Length);
            front.AsSpan(0, n).CopyTo(bands);
            if (bands.Length > n) bands[n..].Clear();
        }
    }

    private void OnDataAvailable(object? sender, NAudio.Wave.WaveInEventArgs e)
    {
        if (_disposed || e.BytesRecorded <= 0) return;
        int frameBytes = _bytesPerSample * _channels;
        if (frameBytes <= 0) return;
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
        lock (_sync) _front ^= 1;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _capture.DataAvailable -= OnDataAvailable;
        try { _capture.StopRecording(); } catch { }
        _capture.Dispose();
    }
}
