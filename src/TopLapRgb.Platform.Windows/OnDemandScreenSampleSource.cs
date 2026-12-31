using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

/// <summary>按需启动的屏幕采样：启动时只轻量探测能力，首次采样才创建 DXGI/GDI 资源，停止时彻底释放。</summary>
public sealed class OnDemandScreenSampleSource : IScreenSampleSource, IScreenCaptureControl, IScreenBackendInfo, IScreenBackendPreference, IScreenTargetControl, IFrameVersionSource, IFramePollSource, IDisposable
{
    private readonly object _sync = new();
    private readonly int _columns;
    private readonly int _rows;
    private readonly Action<string>? _log;
    private readonly bool _dxgiAvailable;
    private readonly string? _dxgiError;
    private string _pref;
    private ScreenSettings _target;
    private bool _wgcLogged;
    private IScreenSampleSource? _active;
    private string? _activeBackend;
    private bool _disposed;

    public int Columns => _columns;
    public int Rows => _rows;
    public string Backend
    {
        get
        {
            lock (_sync)
            {
                if (_activeBackend != null) return _activeBackend;
                if (string.Equals(_pref, LightingOptions.ScreenBackendGdi, StringComparison.Ordinal)) return "GDI";
                return _dxgiAvailable ? "DXGI" : "GDI";
            }
        }
    }

    public bool IsSampling
    {
        get
        {
            lock (_sync) return _active != null;
        }
    }

    public bool HasVersion
    {
        get
        {
            lock (_sync) return _active is IFrameVersionSource { HasVersion: true };
        }
    }

    public long Version
    {
        get
        {
            lock (_sync) return _active is IFrameVersionSource { HasVersion: true } versioned ? versioned.Version : -1;
        }
    }

    private OnDemandScreenSampleSource(int columns, int rows, string pref, bool dxgiAvailable, string? dxgiError, Action<string>? log, ScreenSettings? target)
    {
        _columns = columns;
        _rows = rows;
        _pref = pref;
        _dxgiAvailable = dxgiAvailable;
        _dxgiError = dxgiError;
        _log = log;
        _target = CloneTarget(target);
    }

    public static bool TryCreate(out OnDemandScreenSampleSource? source, out string? error, int columns = 9, int rows = 4, Action<string>? log = null, string? preference = null, ScreenSettings? target = null)
    {
        source = null;
        error = null;
        if (columns <= 0 || rows <= 0)
        {
            error = "网格尺寸无效";
            return false;
        }

        string pref = LightingOptions.NormalizeScreenBackendPref(preference);
        bool dxgi = DxgiScreenSampleSource.Probe(out string? dxgiError);
        if (string.Equals(pref, LightingOptions.ScreenBackendGdi, StringComparison.Ordinal))
        {
            if (!GdiScreenSampleSource.Probe(out string? gdiError))
            {
                error = $"屏幕采样不可用：GDI {gdiError ?? "不可用"}";
                return false;
            }
        }
        else if (!dxgi)
        {
            if (!GdiScreenSampleSource.Probe(out string? gdiError))
            {
                error = $"屏幕采样不可用：DXGI {dxgiError ?? "不可用"}；GDI {gdiError ?? "不可用"}";
                return false;
            }
            log?.Invoke($"DXGI 不可用（{dxgiError}），屏幕采样将在需要时使用 GDI");
        }
        source = new OnDemandScreenSampleSource(columns, rows, pref, dxgi, dxgiError, log, target);
        return true;
    }

    public bool IsBackendAvailable(string backend)
    {
        string pref = LightingOptions.NormalizeScreenBackendPref(backend);
        return pref switch
        {
            LightingOptions.ScreenBackendGdi => true,
            LightingOptions.ScreenBackendDxgi => _dxgiAvailable,
            LightingOptions.ScreenBackendWgc => ScreenBackendSupport.WgcAvailable,
            _ => true,
        };
    }

    public string? BackendUnavailableReason(string backend)
    {
        string pref = LightingOptions.NormalizeScreenBackendPref(backend);
        return pref switch
        {
            LightingOptions.ScreenBackendDxgi when !_dxgiAvailable => _dxgiError ?? "未找到可用的 DXGI 输出",
            LightingOptions.ScreenBackendWgc when !ScreenBackendSupport.WgcAvailable => ScreenBackendSupport.WgcUnavailableReason,
            _ => null,
        };
    }

    public void SetTarget(ScreenSettings settings)
    {
        var next = CloneTarget(settings);
        IScreenTargetControl? activeTarget;
        lock (_sync)
        {
            if (_disposed) return;
            _target = next;
            activeTarget = _active as IScreenTargetControl;
        }
        activeTarget?.SetTarget(next);
    }

    public void Poll()
    {
        IFramePollSource? poll;
        lock (_sync) poll = _active as IFramePollSource;
        poll?.Poll();
    }

    private static ScreenSettings CloneTarget(ScreenSettings? target)
    {
        var copy = (target ?? new ScreenSettings()).Clone();
        copy.Normalize();
        return copy;
    }

    public void SetBackendPreference(string preference)
    {
        string pref = LightingOptions.NormalizeScreenBackendPref(preference);
        IScreenSampleSource? previous = null;
        lock (_sync)
        {
            if (_disposed || string.Equals(_pref, pref, StringComparison.Ordinal)) return;
            _pref = pref;
            if (_active != null)
            {
                previous = _active;
                _active = null;
                _activeBackend = null;
            }
        }
        if (previous is IDisposable disposable)
        {
            try { disposable.Dispose(); } catch { }
        }
        if (previous != null) StartSampling();
    }

    public void StartSampling()
    {
        lock (_sync)
        {
            if (_disposed || _active != null) return;
            var target = _target.Clone();
            if (!string.Equals(_pref, LightingOptions.ScreenBackendGdi, StringComparison.Ordinal))
            {
                if (!ScreenBackendSupport.WgcAvailable && (string.Equals(_pref, LightingOptions.ScreenBackendWgc, StringComparison.Ordinal) || !_wgcLogged))
                {
                    _wgcLogged = true;
                    string fallback = _dxgiAvailable ? "DXGI" : "GDI";
                    _log?.Invoke(string.Equals(_pref, LightingOptions.ScreenBackendWgc, StringComparison.Ordinal)
                        ? $"WGC 不可用（{ScreenBackendSupport.WgcUnavailableReason}），回退至 {fallback}"
                        : $"WGC 不可用（{ScreenBackendSupport.WgcUnavailableReason}），自动回退至 {fallback}");
                }
                if (DxgiScreenSampleSource.TryCreate(out var dxgi, out string? dxgiError, _columns, _rows, _log, target) && dxgi != null)
                {
                    _active = dxgi;
                    _activeBackend = "DXGI";
                    return;
                }
                _log?.Invoke(string.Equals(_pref, LightingOptions.ScreenBackendDxgi, StringComparison.Ordinal)
                    ? $"DXGI 初始化失败（{dxgiError}），回退至 GDI"
                    : $"DXGI 初始化失败（{dxgiError}），自动回退至 GDI");
            }
            if (GdiScreenSampleSource.TryCreate(out var gdi, out string? gdiError, _columns, _rows, _log, target) && gdi != null)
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
