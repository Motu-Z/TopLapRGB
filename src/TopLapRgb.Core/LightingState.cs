using System.Text.Json;

namespace TopLapRgb.Core;

/// <summary>全局参数（与单设备状态分离）；powerEnv 由运行时单独持有。</summary>
public sealed class GlobalLightingState
{
    public AppLifecycle Lifecycle { get; set; } = AppLifecycle.Active;
    public double GlobalSpeedScale { get; set; } = 1;
    public bool UseGlobalInput { get; set; } = true;
    public int IdleTimeoutSeconds { get; set; }
    public int IdleFadeSeconds { get; set; } = 2;
    public int WakeFadeSeconds { get; set; } = 2;
    public string IdleAction { get; set; } = LightingOptions.IdleActionEco;
    public int IdleEcoMaxFps { get; set; } = 8;
    public double IdleEcoBrightnessCap { get; set; } = 0.30;
    public double IdleEcoSpeedScale { get; set; } = 0.8;
    public DcPolicy DcPolicy { get; set; } = DcPolicy.PowerSave;
    public int DcMaxFps { get; set; } = 8;
    public double DcBrightnessCap { get; set; } = 0.30;
    public double DcSpeedScale { get; set; } = 0.8;
    public bool OpenInAppWindow { get; set; } = true;
    public int PreferredPort { get; set; }
    public int LastUsedPort { get; set; }
    public int MasterBrightness { get; set; } = 100;
    public string? PrimaryDeviceKey { get; set; }
    public double SyncCanvasAspect { get; set; } = 16.0 / 9.0;
    public string ScreenBackendPref { get; set; } = LightingOptions.ScreenBackendAuto;
    public string LogLevel { get; set; } = LightingOptions.LogLevelInfo;
    public ScreenSettings Screen { get; set; } = new();
    /// <summary>独立控制台窗口位置（物理像素），由 App 维护；null 表示沿用默认。</summary>
    public WindowPlacementState? Window { get; set; }
    /// <summary>自定义键组（全局，按语义按键 id 存储，跨布局复用）。</summary>
    public List<KeyGroup> KeyGroups { get; set; } = new();
    /// <summary>系统状态阈值/持续规则（全局）。</summary>
    public List<SystemRule> SystemRules { get; set; } = new();
}

/// <summary>控制台窗口位置与尺寸（物理像素）；Maximized 为 true 时 X/Y/Width/Height 为还原后的正常矩形。</summary>
public sealed class WindowPlacementState
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>全局字符串枚举值与归一化（契约大小写与前端一致）。</summary>
public static class LightingOptions
{
    public const string IdleActionOff = "off";
    public const string IdleActionEco = "eco";
    public const string ScreenBackendAuto = "Auto";
    public const string ScreenBackendWgc = "WGC";
    public const string ScreenBackendDxgi = "DXGI";
    public const string ScreenBackendGdi = "GDI";
    public const string ScreenModeFullscreen = "fullscreen";
    public const string ScreenModeWindow = "window";
    public const string ScreenModeRoi = "roi";
    public const string LogLevelDebug = "debug";
    public const string LogLevelInfo = "info";
    public const string LogLevelWarn = "warn";
    public const string LogLevelError = "error";

    public static string NormalizeIdleAction(string? value) =>
        string.Equals(value?.Trim(), IdleActionEco, StringComparison.OrdinalIgnoreCase) ? IdleActionEco : IdleActionOff;

    public static string NormalizeScreenBackendPref(string? value)
    {
        string v = value?.Trim() ?? "";
        if (string.Equals(v, ScreenBackendWgc, StringComparison.OrdinalIgnoreCase)) return ScreenBackendWgc;
        if (string.Equals(v, ScreenBackendDxgi, StringComparison.OrdinalIgnoreCase)) return ScreenBackendDxgi;
        if (string.Equals(v, ScreenBackendGdi, StringComparison.OrdinalIgnoreCase)) return ScreenBackendGdi;
        return ScreenBackendAuto;
    }

    public static string NormalizeScreenTargetMode(string? value)
    {
        string v = value?.Trim() ?? "";
        if (string.Equals(v, ScreenModeWindow, StringComparison.OrdinalIgnoreCase)) return ScreenModeWindow;
        if (string.Equals(v, ScreenModeRoi, StringComparison.OrdinalIgnoreCase)) return ScreenModeRoi;
        return ScreenModeFullscreen;
    }

    public static string NormalizeLogLevel(string? value)
    {
        string v = value?.Trim() ?? "";
        if (string.Equals(v, LogLevelDebug, StringComparison.OrdinalIgnoreCase)) return LogLevelDebug;
        if (string.Equals(v, LogLevelWarn, StringComparison.OrdinalIgnoreCase)) return LogLevelWarn;
        if (string.Equals(v, LogLevelError, StringComparison.OrdinalIgnoreCase)) return LogLevelError;
        return LogLevelInfo;
    }
}

/// <summary>归一化屏幕区域（x/y/w/h 均在 0..1，且 x+w、y+h 裁剪在 1 以内）。</summary>
public sealed class ScreenRoi
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 1;
    public double H { get; set; } = 1;

    public ScreenRoi Clone() => new() { X = X, Y = Y, W = W, H = H };

    public ScreenRoi Normalize()
    {
        double x = double.IsFinite(X) ? Math.Clamp(X, 0.0, 1.0) : 0.0;
        double y = double.IsFinite(Y) ? Math.Clamp(Y, 0.0, 1.0) : 0.0;
        double w = double.IsFinite(W) ? Math.Clamp(W, 0.0, 1.0) : 1.0;
        double h = double.IsFinite(H) ? Math.Clamp(H, 0.0, 1.0) : 1.0;
        if (x + w > 1.0) w = 1.0 - x;
        if (y + h > 1.0) h = 1.0 - y;
        if (w <= 0.001 || h <= 0.001) return new ScreenRoi();
        return new ScreenRoi { X = x, Y = y, W = w, H = h };
    }

    public bool SameAs(ScreenRoi? other) =>
        other != null && X.Equals(other.X) && Y.Equals(other.Y) && W.Equals(other.W) && H.Equals(other.H);
}

/// <summary>屏幕同步目标设置（全屏 / 当前窗口 / 自定义归一化区域）。</summary>
public sealed class ScreenSettings
{
    public string Mode { get; set; } = LightingOptions.ScreenModeFullscreen;
    public string? DisplayId { get; set; }
    public ScreenRoi? Roi { get; set; }
    public long? WindowHandle { get; set; }
    public string? WindowTitle { get; set; }

    public ScreenSettings Clone() => new()
    {
        Mode = Mode,
        DisplayId = DisplayId,
        Roi = Roi?.Clone(),
        WindowHandle = WindowHandle,
        WindowTitle = WindowTitle,
    };

    public void Normalize()
    {
        Mode = LightingOptions.NormalizeScreenTargetMode(Mode);
        DisplayId = string.IsNullOrWhiteSpace(DisplayId) ? null : DisplayId.Trim();
        if (WindowHandle is <= 0) WindowHandle = null;
        if (WindowHandle == null) WindowTitle = null;
        else WindowTitle = string.IsNullOrWhiteSpace(WindowTitle) ? null : WindowTitle.Trim();
        if (Roi != null) Roi = Roi.Normalize();
        if (Mode == LightingOptions.ScreenModeRoi) Roi ??= new ScreenRoi();
    }

    public bool SameTarget(ScreenSettings? other)
    {
        if (other == null) return false;
        return string.Equals(Mode, other.Mode, StringComparison.Ordinal)
            && string.Equals(DisplayId, other.DisplayId, StringComparison.Ordinal)
            && WindowHandle == other.WindowHandle
            && string.Equals(WindowTitle, other.WindowTitle, StringComparison.Ordinal)
            && (Roi == null ? other.Roi == null : Roi.SameAs(other.Roi));
    }
}

/// <summary>超时行为：熄灯或省电。</summary>
public enum DeviceIdleBehavior
{
    Blackout,
    Eco,
}

/// <summary>单设备自动超时覆写；null 跟随全局。TimeoutSeconds 为 0 表示从不超时。</summary>
public sealed class DeviceIdleOverride
{
    public int TimeoutSeconds { get; set; }
    public DeviceIdleBehavior Behavior { get; set; } = DeviceIdleBehavior.Blackout;
    public int? IdleFadeSeconds { get; set; }
    public int? WakeFadeSeconds { get; set; }
    public int? IdleEcoMaxFps { get; set; }
    public double? IdleEcoBrightnessCap { get; set; }
    public double? IdleEcoSpeedScale { get; set; }
}

/// <summary>单设备灯光状态（devices[key]）。</summary>
public sealed class DeviceLightingState
{
    public string? Alias { get; set; }
    public bool Enabled { get; set; } = true;
    public string LayoutId { get; set; } = "";
    /// <summary>follow 为 linked 的兼容写法；ZIndex 仅决定画布预览叠放顺序，不参与光效采样。</summary>
    public string SyncMode { get; set; } = "independent";
    public CoordRect CoordRect { get; set; } = new();
    public int ZIndex { get; set; }
    public double Brightness { get; set; } = 1;
    public DeviceControlSource ControlSource { get; set; } = DeviceControlSource.Software;
    public int TargetFps { get; set; } = 15;
    /// <summary>自动空闲覆写；null 跟随全局。</summary>
    public DeviceIdleOverride? IdleOverride { get; set; }
    public List<LayerState> Layers { get; set; } = new();
}

/// <summary>完整状态文档（global + 每设备；含未挂载设备的历史条目）。</summary>
public sealed class LightingStateDocument
{
    public GlobalLightingState Global { get; set; } = new();
    public Dictionary<string, DeviceLightingState> Devices { get; set; } = new(StringComparer.Ordinal);
}

public sealed class LightingState
{
    public HwCapability HwCap { get; set; } = HwCapability.PerKey;
    public RunMode RunMode { get; set; } = RunMode.ActiveSoftware;
    public PowerEnv PowerEnv { get; set; } = PowerEnv.AC;
    public double Brightness { get; set; } = 1;
    public int TargetFps { get; set; } = 15;
    public double GlobalSpeedScale { get; set; } = 1;
    public bool UseGlobalInput { get; set; } = true;
    public int IdleTimeoutSeconds { get; set; }
    public int IdleFadeSeconds { get; set; } = 2;
    public int WakeFadeSeconds { get; set; } = 2;
    public string IdleAction { get; set; } = LightingOptions.IdleActionEco;
    public int IdleEcoMaxFps { get; set; } = 8;
    public double IdleEcoBrightnessCap { get; set; } = 0.30;
    public double IdleEcoSpeedScale { get; set; } = 0.8;
    public DcPolicy DcPolicy { get; set; } = DcPolicy.PowerSave;
    public int DcMaxFps { get; set; } = 8;
    public double DcBrightnessCap { get; set; } = 0.30;
    public double DcSpeedScale { get; set; } = 0.8;
    public bool OpenInAppWindow { get; set; } = true;
    public int PreferredPort { get; set; }
    public int LastUsedPort { get; set; }
    /// <summary>当前全局自定义键组（运行期由 Host 注入，供特效按键组渲染/触发）。</summary>
    public List<KeyGroup>? KeyGroups { get; set; }
    public List<LayerState> Layers { get; set; } = new();
}

public sealed class LayerState
{
    public string Id { get; set; } = "";
    public string Effect { get; set; } = "static-solid";
    public bool Visible { get; set; } = true;
    public string Blend { get; set; } = "Normal";
    public double Opacity { get; set; } = 1;
    public bool LumaKey { get; set; }
    public Dictionary<string, string>? Params { get; set; }
    public int[]? Mask { get; set; }
    public Dictionary<int, string>? KeyColors { get; set; }
}

public static class DefaultState
{
    public static LightingState Create() => new()
    {
        Brightness = 1,
        Layers =
        [
            new LayerState
            {
                Id = "l1",
                Effect = "wave",
                Blend = "Normal",
                Opacity = 1,
                Params = new Dictionary<string, string>
                {
                    ["style"] = "linear",
                    ["colorMode"] = "multi",
                    ["color"] = "#9bc0c9",
                    ["color2"] = "#6f8fd8",
                    ["palette"] = "#e06c75,#76c493,#6ea8d6",
                    ["direction"] = "0",
                    ["bands"] = "2",
                    ["speed"] = "1.0",
                },
            },
        ],
    };
}
