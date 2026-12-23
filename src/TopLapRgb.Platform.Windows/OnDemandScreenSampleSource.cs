using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

/// <summary>按需启动的屏幕采样：启动时只轻量探测能力，首次采样才创建 DXGI/GDI 资源，停止时彻底释放。</summary>
public sealed class OnDemandScreenSampleSource : IScreenSampleSource, IScreenCaptureControl, IScreenBackendInfo, IDisposable
{
    private readonly object _sync = new();
    private readonly int _columns;
    private readonly int _rows;
    private readonly Action<string>? _log;
    private readonly bool _preferDxgi;
    private IScreenSampleSource? _active;
    private string? _activeBackend;
    private bool _disposed;

    public int Columns => _columns;
    public int Rows => _rows;
    public string Backend
    {
        get
        {
            lock (_sync) return _activeBackend ?? (_preferDxgi ? "DXGI" : "GDI");
        }
    }

    public bool IsSampling
    {
        get
        {
            lock (_sync) return _active != null;
        }
    }

    private OnDemandScreenSampleSource(int columns, int rows, bool preferDxgi, Action<string>? log)
    {
        _columns = columns;
        _rows = rows;
        _preferDxgi = preferDxgi;
        _log = log;
    }

    public static bool TryCreate(out OnDemandScreenSampleSource? source, out string? error, int columns = 9, int rows = 4, Action<string>? log = null)
    {
        source = null;
        error = null;
        if (columns <= 0 || rows <= 0)
        {
            error = "网格尺寸无效";
            return false;
        }

        bool dxgi = DxgiScreenSampleSource.Probe(out string? dxgiError);
        if (!dxgi)
        {
            if (!GdiScreenSampleSource.Probe(out string? gdiError))
            {
                error = $"屏幕采样不可用：DXGI {dxgiError ?? "不可用"}；GDI {gdiError ?? "不可用"}";
                return false;
            }
            log?.Invoke($"DXGI 不可用（{dxgiError}），屏幕采样将在需要时使用 GDI");
        }
        source = new OnDemandScreenSampleSource(columns, rows, dxgi, log);
        return true;
    }

    public void StartSampling()
    {
        lock (_sync)
        {
            if (_disposed || _active != null) return;
            if (_preferDxgi)
            {
                if (DxgiScreenSampleSource.TryCreate(out var dxgi, out string? dxgiError, _columns, _rows, _log) && dxgi != null)
                {
                    _active = dxgi;
                    _activeBackend = "DXGI";
                    return;
                }
                _log?.Invoke($"DXGI 初始化失败（{dxgiError}），自动回退至 GDI");
            }
            if (GdiScreenSampleSource.TryCreate(out var gdi, out string? gdiError, _columns, _rows, _log) && gdi != null)
            {
                _active = gdi;
                _activeBackend = "GDI";
                return;
            }
            _log?.Invoke($"屏幕采样启动失败：{gdiError}");
        }
    }

    public void StopSampling()
    {
        IDisposable? previous;
        lock (_sync)
        {
            previous = _active as IDisposable;
            _active = null;
            _activeBackend = null;
        }
        try { previous?.Dispose(); } catch { }
    }

    public void Sample(Span<RgbColor> grid)
    {
        IScreenSampleSource? active;
        lock (_sync) active = _active;
        if (active == null)
        {
            grid.Clear();
            return;
        }
        active.Sample(grid);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        StopSampling();
    }
}
