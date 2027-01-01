using System.Runtime.InteropServices;
using SharpGen.Runtime;
using TopLapRgb.Core;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace TopLapRgb.Platform.Windows;

public sealed class DxgiScreenSampleSource : IScreenSampleSource, IScreenTargetControl, IFrameVersionSource, IFramePollSource, IDisposable
{
    private const int SamplesPerAxis = 4;
    private const int FailureLogThreshold = 5;
    private const int MinCaptureIntervalMs = 66;
    private const int DemandWindowMs = 500;
    private const int IdlePollMs = 50;
    private const int AccessLostBackoffMs = 250;

    private readonly object _sync = new();
    private readonly RgbColor[][] _grids;
    private readonly Action<string>? _log;
    private int _front;
    private long _frameCount;
    private long _frameVersion;
    private long _lastFrameTicks;
    private long _lastSampleTicks;
    private volatile bool _hasFirstFrame;
    private ScreenSettings _target;
    private ScreenRect _outputRect;
    private bool _targetLost;
    private Thread? _thread;
    private volatile bool _stop;
    private int _disposed;
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _staging;
    private uint _stagingWidth, _stagingHeight;
    private Format _stagingFormat;

    public int Columns { get; }
    public int Rows { get; }
    public long FrameCount => Volatile.Read(ref _frameCount);
    public long LastFrameTicks => Volatile.Read(ref _lastFrameTicks);
    public bool HasFirstFrame => _hasFirstFrame;
    public string? InitializeError { get; private set; }
    public long Version => Volatile.Read(ref _frameVersion);
    public bool HasVersion => true;

    private DxgiScreenSampleSource(int columns, int rows, Action<string>? log, ScreenSettings? target)
    {
        Columns = columns;
        Rows = rows;
        _log = log;
        _grids = [new RgbColor[columns * rows], new RgbColor[columns * rows]];
        _target = CloneTarget(target);
    }

    public void SetTarget(ScreenSettings settings)
    {
        var next = CloneTarget(settings);
        lock (_sync)
        {
            if (_disposed != 0 || _target.SameTarget(next)) return;
            _target = next;
            Interlocked.Increment(ref _frameVersion);
            Volatile.Write(ref _lastFrameTicks, 0);
            Volatile.Write(ref _lastSampleTicks, Environment.TickCount64);
        }
    }

    public void Poll() => Volatile.Write(ref _lastSampleTicks, Environment.TickCount64);

    private static ScreenSettings CloneTarget(ScreenSettings? target)
    {
        var copy = (target ?? new ScreenSettings()).Clone();
        copy.Normalize();
        return copy;
    }

    // 轻量探测：只枚举输出存在性。实际可用性以 TryCreate（按适配器创建 D3D 设备）为准。
    public static bool Probe(out string? error)
    {
        error = null;
        try
        {
            using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint ai = 0; ; ai++)
            {
                if (factory.EnumAdapters1(ai, out IDXGIAdapter1 adapter).Failure) break;
                try
                {
                    uint oi = 0;
                    while (true)
                    {
                        if (adapter.EnumOutputs(oi++, out IDXGIOutput output).Failure) break;
                        output.Dispose();
                        return true;
                    }
                }
                finally
                {
                    adapter.Dispose();
                }
            }
            error = "未找到可用的 DXGI 输出";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TryCreate(out DxgiScreenSampleSource? source, out string? error, int columns = 9, int rows = 4, Action<string>? log = null, ScreenSettings? target = null)
    {
        source = null;
        error = null;
        var instance = new DxgiScreenSampleSource(columns, rows, log, target);
        if (!instance.Initialize(out error))
        {
            instance.Dispose();
            return false;
        }
        source = instance;
        return true;
    }

    private bool Initialize(out string? error)
    {
        error = null;
        try
        {
            if (!TryCreateDuplication(out _duplication, out _outputRect, out string? dupError))
            {
                error = dupError ?? "未找到可用的 DXGI 输出（Desktop Duplication 不可用）";
                return false;
            }
            _thread = new Thread(CaptureLoop) { IsBackground = true, Name = "TopLapRgb.DxgiCapture" };
            _thread.Start();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    // 按输出所属适配器创建 D3D 设备再建立桌面复制，避免默认适配器与输出不在同一 GPU 时 DuplicateOutput 全部失败。
    private bool TryCreateDuplication(out IDXGIOutputDuplication? duplication, out ScreenRect desktop, out string? error)
    {
        duplication = null;
        desktop = default;
        error = null;
        string? deviceError = null;
        using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint ai = 0; ; ai++)
        {
            if (factory.EnumAdapters1(ai, out IDXGIAdapter1 adapter).Failure) break;
            ID3D11Device? device = null;
            ID3D11DeviceContext? context = null;
            try
            {
                Result result = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                    [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                    out device, out context);
                if (result.Failure || device == null || context == null)
                {
                    deviceError = "D3D11CreateDevice 失败：0x" + result.Code.ToString("X8");
                    continue;
                }
                for (uint oi = 0; ; oi++)
                {
                    if (adapter.EnumOutputs(oi, out IDXGIOutput output).Failure) break;
                    try
                    {
                        var bounds = output.Description.DesktopCoordinates;
                        using var output1 = output.QueryInterface<IDXGIOutput1>();
                        var dup = output1.DuplicateOutput(device);
                        if (dup != null)
                        {
                            _device?.Dispose();
                            _context?.Dispose();
                            _device = device;
                            _context = context;
                            device = null;
                            context = null;
                            duplication = dup;
                            desktop = new ScreenRect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
                            if (desktop.IsEmpty) desktop = ScreenTargetResolver.GetVirtualScreenRect();
                            return true;
                        }
                    }
                    catch (SharpGenException)
                    {
                    }
                    finally
                    {
                        output.Dispose();
                    }
                }
            }
            finally
            {
                context?.Dispose();
                device?.Dispose();
                adapter.Dispose();
            }
        }
        error = deviceError ?? "未找到可用的 DXGI 输出（Desktop Duplication 不可用）";
        return false;
    }

    private unsafe void CaptureLoop()
    {
        int consecutiveFailures = 0;
        while (!_stop)
        {
            if (_duplication == null || _device == null || _context == null) break;
            long now = Environment.TickCount64;
            if (_hasFirstFrame)
            {
                long lastDemand = Volatile.Read(ref _lastSampleTicks);
                if (lastDemand == 0 || now - lastDemand > DemandWindowMs)
                {
                    Thread.Sleep(IdlePollMs);
                    continue;
                }
            }
            long lastCapture = Volatile.Read(ref _lastFrameTicks);
            if (lastCapture != 0)
            {
                long sinceCapture = now - lastCapture;
                if (sinceCapture >= 0 && sinceCapture < MinCaptureIntervalMs)
                {
                    Thread.Sleep((int)(MinCaptureIntervalMs - sinceCapture));
                    continue;
                }
            }
            ScreenSettings target;
            lock (_sync) target = _target;
            var region = ScreenTargetResolver.Resolve(target, _outputRect, out ScreenTargetFailure failure);
            if (failure != ScreenTargetFailure.None)
            {
                HandleTargetLost(failure);
                PublishBlack();
                Volatile.Write(ref _lastFrameTicks, now);
                continue;
            }
            ClearTargetLost();
            Result result = _duplication.AcquireNextFrame(500, out OutduplFrameInfo _, out IDXGIResource? resource);
            if (result.Failure || resource == null)
            {
                if (result.Code == unchecked((int)0x887A0027)) continue; // DXGI_ERROR_WAIT_TIMEOUT
                if (result.Code == unchecked((int)0x887A0026)) // DXGI_ERROR_ACCESS_LOST
                {
                    resource?.Dispose();
                    if (!RecoverDuplication()) break;
                    Thread.Sleep(AccessLostBackoffMs);
                    continue;
                }
                consecutiveFailures++;
                if (consecutiveFailures > FailureLogThreshold && (consecutiveFailures == FailureLogThreshold + 1 || consecutiveFailures % 50 == 0))
                    ReportCaptureError($"DXGI AcquireNextFrame 连续失败 {consecutiveFailures} 次：0x{result.Code:X8}");
                Thread.Sleep(100);
                continue;
            }
            try
            {
                using var texture = resource.QueryInterface<ID3D11Texture2D>();
                var desc = texture.Description;
                if (desc.Format != Format.B8G8R8A8_UNorm && desc.Format != Format.R8G8B8A8_UNorm) continue;
                if (_staging == null || _stagingWidth != desc.Width || _stagingHeight != desc.Height || _stagingFormat != desc.Format)
                {
                    _staging?.Dispose();
                    var stagingDesc = new Texture2DDescription
                    {
                        Width = desc.Width,
                        Height = desc.Height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = desc.Format,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Staging,
                        BindFlags = BindFlags.None,
                        CPUAccessFlags = CpuAccessFlags.Read,
                        MiscFlags = ResourceOptionFlags.None,
                    };
                    _staging = _device.CreateTexture2D(stagingDesc);
                    _stagingWidth = desc.Width;
                    _stagingHeight = desc.Height;
                    _stagingFormat = desc.Format;
                }
                _context.CopyResource(_staging, texture);
                var mapped = _context.Map(_staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    int width = (int)desc.Width;
                    int height = (int)desc.Height;
                    int relX = (int)((long)(region.X - _outputRect.X) * width / Math.Max(1, _outputRect.Width));
                    int relY = (int)((long)(region.Y - _outputRect.Y) * height / Math.Max(1, _outputRect.Height));
                    int relW = (int)((long)region.Width * width / Math.Max(1, _outputRect.Width));
                    int relH = (int)((long)region.Height * height / Math.Max(1, _outputRect.Height));
                    relX = Math.Clamp(relX, 0, Math.Max(0, width - 1));
                    relY = Math.Clamp(relY, 0, Math.Max(0, height - 1));
                    relW = Math.Clamp(relW, 1, width - relX);
                    relH = Math.Clamp(relH, 1, height - relY);
                    SampleGrid(mapped, width, height, desc.Format, relX, relY, relW, relH);
                    consecutiveFailures = 0;
                    long count = Interlocked.Increment(ref _frameCount);
                    Volatile.Write(ref _lastFrameTicks, Environment.TickCount64);
                    if (!_hasFirstFrame)
                    {
                        _hasFirstFrame = true;
                        int avg = ComputeAverageBrightness(_grids[_front]);
                        ReportInfo($"屏幕取色后端已启用：DXGI（首帧均亮 {avg}）");
                    }
                    _ = count;
                }
                finally
                {
                    _context.Unmap(_staging, 0);
                }
            }
            catch (SharpGenException ex)
            {
                consecutiveFailures++;
                if (consecutiveFailures > FailureLogThreshold && (consecutiveFailures == FailureLogThreshold + 1 || consecutiveFailures % 50 == 0))
                    ReportCaptureError($"DXGI 抓帧异常连续 {consecutiveFailures} 次：0x{ex.HResult:X8} {ex.Message}");
                Thread.Sleep(50);
            }
            finally
            {
                resource.Dispose();
                try { _duplication.ReleaseFrame(); } catch (SharpGenException) { }
            }
        }
    }

    private void ReportInfo(string message)
    {
        if (_log != null) _log(message);
        else Console.WriteLine(message);
    }

    private void ReportCaptureError(string message)
    {
        if (_log != null) _log(message);
        else Console.Error.WriteLine("[DXGI] " + message);
    }

    private static int ComputeAverageBrightness(RgbColor[] grid)
    {
        if (grid.Length == 0) return 0;
        long sum = 0;
        for (int i = 0; i < grid.Length; i++)
            sum += (grid[i].R + grid[i].G + grid[i].B) / 3;
        return (int)(sum / grid.Length);
    }

    private void HandleTargetLost(ScreenTargetFailure failure)
    {
        if (_targetLost) return;
        _targetLost = true;
        ReportCaptureError(failure switch
        {
            ScreenTargetFailure.WindowMinimized => "屏幕同步目标窗口已最小化，已淡出至黑色",
            ScreenTargetFailure.WindowNotFound => "屏幕同步目标窗口已关闭或不可见，已淡出至黑色",
            _ => "屏幕同步目标区域不在可见桌面内，已淡出至黑色",
        });
    }

    private void ClearTargetLost()
    {
        if (!_targetLost) return;
        _targetLost = false;
        ReportInfo("屏幕同步目标已恢复");
    }

    private void PublishBlack()
    {
        lock (_sync)
        {
            var next = _grids[_front ^ 1];
            next.AsSpan().Fill(new RgbColor(0, 0, 0, 255));
            bool changed = !next.AsSpan().SequenceEqual(_grids[_front]);
            _front ^= 1;
            if (changed) Interlocked.Increment(ref _frameVersion);
        }
    }

    private unsafe void SampleGrid(MappedSubresource mapped, int width, int height, Format format, int regionX, int regionY, int regionWidth, int regionHeight)
    {
        var grid = _grids[_front ^ 1];
        byte* data = (byte*)mapped.DataPointer;
        int pitch = (int)mapped.RowPitch;
        bool bgr = format != Format.R8G8B8A8_UNorm;
        const int sampleCount = SamplesPerAxis * SamplesPerAxis;
        for (int r = 0; r < Rows; r++)
        {
            float cellY0 = regionY + r * (float)regionHeight / Rows;
            float cellY1 = regionY + (r + 1) * (float)regionHeight / Rows;
            for (int c = 0; c < Columns; c++)
            {
                float cellX0 = regionX + c * (float)regionWidth / Columns;
                float cellX1 = regionX + (c + 1) * (float)regionWidth / Columns;
                int sumR = 0, sumG = 0, sumB = 0;
                for (int sy = 0; sy < SamplesPerAxis; sy++)
                {
                    int y = Math.Clamp((int)(cellY0 + (sy + 0.5f) / SamplesPerAxis * (cellY1 - cellY0)), 0, height - 1);
                    byte* row = data + (long)y * pitch;
                    for (int sx = 0; sx < SamplesPerAxis; sx++)
                    {
                        int x = Math.Clamp((int)(cellX0 + (sx + 0.5f) / SamplesPerAxis * (cellX1 - cellX0)), 0, width - 1);
                        byte* px = row + (long)x * 4;
                        if (bgr)
                        {
                            sumB += px[0];
                            sumG += px[1];
                            sumR += px[2];
                        }
                        else
                        {
                            sumR += px[0];
                            sumG += px[1];
                            sumB += px[2];
                        }
                    }
                }
                grid[r * Columns + c] = new RgbColor(
                    (byte)(sumR / sampleCount),
                    (byte)(sumG / sampleCount),
                    (byte)(sumB / sampleCount),
                    255);
            }
        }
        lock (_sync)
        {
            bool changed = !grid.AsSpan().SequenceEqual(_grids[_front]);
            _front ^= 1;
            if (changed) Interlocked.Increment(ref _frameVersion);
        }
    }

    public void Sample(Span<RgbColor> grid)
    {
        Volatile.Write(ref _lastSampleTicks, Environment.TickCount64);
        lock (_sync)
        {
            var front = _grids[_front];
            int n = Math.Min(grid.Length, front.Length);
            front.AsSpan(0, n).CopyTo(grid);
            if (grid.Length > n) grid[n..].Clear();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop = true;
        var thread = _thread;
        _thread = null;
        if (thread != null)
        {
            if (thread == Thread.CurrentThread || !thread.Join(2000))
            {
                ReportCaptureError("DXGI 采集线程未退出，跳过释放设备资源");
                return;
            }
        }
        _staging?.Dispose();
        _staging = null;
        _duplication?.Dispose();
        _duplication = null;
        _context?.Dispose();
        _context = null;
        _device?.Dispose();
        _device = null;
    }

    private bool RecoverDuplication()
    {
        try
        {
            _duplication?.Dispose();
            _duplication = null;
            _staging?.Dispose();
            _staging = null;
            _stagingWidth = 0;
            _stagingHeight = 0;
            if (!TryCreateDuplication(out var duplication, out var desktop, out _) || duplication == null)
            {
                ReportCaptureError("DXGI 输出丢失且重建失败，已停止屏幕取色");
                return false;
            }
            _duplication = duplication;
            _outputRect = desktop;
            ReportInfo("DXGI 输出丢失，已重建桌面复制");
            return true;
        }
        catch (Exception ex)
        {
            ReportCaptureError("DXGI 输出重建异常：" + ex.GetType().Name + " " + ex.Message);
            return false;
        }
    }
}
