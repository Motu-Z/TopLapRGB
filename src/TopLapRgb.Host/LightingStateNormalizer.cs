using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>运行时状态文档归一化：裁剪越界值、补齐默认对象，不持有运行时状态。</summary>
internal static class LightingStateNormalizer
{
    internal static LightingStateDocument NormalizeDocument(LightingStateDocument doc)
    {
        var result = new LightingStateDocument
        {
            Global = NormalizeGlobal(doc.Global ?? new GlobalLightingState()),
        };
        if (doc.Devices != null)
        {
            foreach (var (key, state) in doc.Devices)
            {
                if (string.IsNullOrWhiteSpace(key) || state == null) continue;
                result.Devices[key] = NormalizeDevice(state);
            }
        }
        return result;
    }

    internal static GlobalLightingState NormalizeGlobal(GlobalLightingState g)
    {
        g.Lifecycle = g.Lifecycle is AppLifecycle.Active or AppLifecycle.Idle ? g.Lifecycle : AppLifecycle.Active;
        g.IdleTimeoutSeconds = Math.Max(0, g.IdleTimeoutSeconds);
        g.IdleFadeSeconds = Math.Clamp(g.IdleFadeSeconds, 0, 60);
        g.WakeFadeSeconds = Math.Clamp(g.WakeFadeSeconds, 0, 60);
        g.IdleAction = LightingOptions.NormalizeIdleAction(g.IdleAction);
        g.IdleEcoMaxFps = Math.Clamp(g.IdleEcoMaxFps <= 0 ? 8 : g.IdleEcoMaxFps, 1, 30);
        g.IdleEcoBrightnessCap = double.IsFinite(g.IdleEcoBrightnessCap) ? Math.Clamp(g.IdleEcoBrightnessCap, 0.05, 1.0) : 0.30;
        g.IdleEcoSpeedScale = double.IsFinite(g.IdleEcoSpeedScale) ? Math.Clamp(g.IdleEcoSpeedScale, 0.2, 1.5) : 0.8;
        g.DcPolicy = g.DcPolicy is DcPolicy.Normal or DcPolicy.PowerSave or DcPolicy.Off ? g.DcPolicy : DcPolicy.PowerSave;
        g.DcMaxFps = Math.Clamp(g.DcMaxFps <= 0 ? 8 : g.DcMaxFps, 1, 30);
        g.DcBrightnessCap = double.IsFinite(g.DcBrightnessCap) ? Math.Clamp(g.DcBrightnessCap, 0, 1) : 0.30;
        g.DcSpeedScale = double.IsFinite(g.DcSpeedScale) ? Math.Clamp(g.DcSpeedScale, 0.1, 2.0) : 0.8;
        g.PreferredPort = IsValidPort(g.PreferredPort) ? g.PreferredPort : 0;
        g.LastUsedPort = IsValidPort(g.LastUsedPort) ? g.LastUsedPort : 0;
        g.MasterBrightness = Math.Clamp(g.MasterBrightness, 0, 100);
        g.PrimaryDeviceKey = string.IsNullOrWhiteSpace(g.PrimaryDeviceKey) ? null : g.PrimaryDeviceKey.Trim();
        if (!double.IsFinite(g.SyncCanvasAspect) || g.SyncCanvasAspect <= 0) g.SyncCanvasAspect = 16.0 / 9.0;
        g.ScreenBackendPref = LightingOptions.NormalizeScreenBackendPref(g.ScreenBackendPref);
        g.LogLevel = LightingOptions.NormalizeLogLevel(g.LogLevel);
        g.Screen = g.Screen ?? new ScreenSettings();
        g.Screen.Normalize();
        if (g.Window is { } w && (w.Width <= 0 || w.Height <= 0 || w.X <= -30000 || w.Y <= -30000))
            g.Window = null;
        g.KeyGroups = NormalizeKeyGroups(g.KeyGroups);
        g.SystemRules = SystemRuleNormalizer.Normalize(g.SystemRules);
        return g;
    }

    internal static List<KeyGroup> NormalizeKeyGroups(IEnumerable<KeyGroup>? groups) => KeyGroupRules.Normalize(groups);

    internal static DeviceLightingState NormalizeDevice(DeviceLightingState s)
    {
        s.Alias = string.IsNullOrWhiteSpace(s.Alias) ? null : s.Alias.Trim();
        s.Brightness = Math.Clamp(s.Brightness, 0, 1);
        s.TargetFps = Math.Clamp(s.TargetFps <= 0 ? 15 : s.TargetFps, 1, 60);
        if (s.IdleOverride is { } idle)
        {
            idle.TimeoutSeconds = Math.Clamp(idle.TimeoutSeconds, 0, 86400);
            if (idle.Behavior is not (DeviceIdleBehavior.Blackout or DeviceIdleBehavior.Eco))
                idle.Behavior = DeviceIdleBehavior.Blackout;
            if (idle.IdleFadeSeconds is { } idleFade) idle.IdleFadeSeconds = Math.Clamp(idleFade, 0, 60);
            if (idle.WakeFadeSeconds is { } wakeFade) idle.WakeFadeSeconds = Math.Clamp(wakeFade, 0, 60);
            if (idle.IdleEcoMaxFps is { } ecoFps) idle.IdleEcoMaxFps = Math.Clamp(ecoFps <= 0 ? 8 : ecoFps, 1, 30);
            if (idle.IdleEcoBrightnessCap is { } ecoBrightness) idle.IdleEcoBrightnessCap = double.IsFinite(ecoBrightness) ? Math.Clamp(ecoBrightness, 0.05, 1.0) : 0.30;
            if (idle.IdleEcoSpeedScale is { } ecoSpeed) idle.IdleEcoSpeedScale = double.IsFinite(ecoSpeed) ? Math.Clamp(ecoSpeed, 0.2, 1.5) : 0.8;
        }
        s.ControlSource = s.ControlSource is DeviceControlSource.Software or DeviceControlSource.Firmware or DeviceControlSource.Native
            ? s.ControlSource : DeviceControlSource.Software;
        s.SyncMode = HotkeyConfigJson.NormalizeSyncMode(s.SyncMode);
        s.CoordRect = NormalizeCoordRect(s.CoordRect);
        s.Layers ??= new List<LayerState>();
        s.Layers.RemoveAll(l => l == null);
        s.LayoutId ??= "";
        return s;
    }

    internal static bool IsValidPort(int port) => port == 0 || (port >= 1024 && port <= 65535);

    private const float MaxCoordExtent = 16f;

    internal static CoordRect NormalizeCoordRect(CoordRect? r)
    {
        if (r is null
            || !float.IsFinite(r.X) || !float.IsFinite(r.Y) || !float.IsFinite(r.W) || !float.IsFinite(r.H)
            || !(r.W > 1e-4f) || !(r.H > 1e-4f))
            return new CoordRect();
        return new CoordRect(
            Math.Clamp(r.X, 0f, MaxCoordExtent),
            Math.Clamp(r.Y, 0f, MaxCoordExtent),
            Math.Clamp(r.W, 0f, MaxCoordExtent),
            Math.Clamp(r.H, 0f, MaxCoordExtent));
    }
}
