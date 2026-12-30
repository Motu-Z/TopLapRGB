using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Rk;

/// <summary>RK R98 固件预设控制器：预设对应固件内置灯效，切换时写 0x80 配置块模式字节。</summary>
internal sealed class RkFirmwareController : IFirmwareController
{
    private readonly RkLightingDevice _device;
    private volatile FirmwareState _state = new(true, false, false, null, RkBuiltInEffects.Presets);
    private readonly HardwareCapabilityReport _capabilities = new(HwCapability.PerKey, true, false, true, false);

    public RkFirmwareController(RkLightingDevice device) => _device = device;

    public HardwareCapabilityReport Capabilities => _capabilities;
    public FirmwareState State
    {
        get
        {
            var state = _state;
            FirmwareEffectParams? current = null;
            if (state.ActivePreset != null
                && _device.TryGetTuning(out RkTuning tuning)
                && (tuning.BrightnessSupported || tuning.SpeedSupported || tuning.ColorSupported))
            {
                int? brightness = tuning.BrightnessSupported ? tuning.Brightness * 25 : null;
                int? speed = tuning.SpeedSupported ? LevelToSpeedValue(tuning.Speed) : null;
                IReadOnlyList<RgbColor>? colors = tuning.ColorSupported ? _device.GetCurrentPalette() : null;
                bool? mix = tuning.MixSupported ? tuning.Mix : null;
                current = new FirmwareEffectParams(brightness, speed, null, colors, mix);
            }
            return state with { CurrentParams = current };
        }
    }

    public bool SwitchPreset(string presetId, bool persist) => ApplyPreset(presetId, null, persist);

    public bool ApplyPreset(string presetId, FirmwareEffectParams? options, bool persist)
    {
        if (persist) return false;
        if (!RkBuiltInEffects.TryGetMode(presetId, out byte mode)) return false;
        if (!string.Equals(_state.ActivePreset, presetId, StringComparison.Ordinal)
            && !_device.SwitchBuiltInMode(mode, presetId)) return false;
        if (options == null) return true;
        bool ok = true;
        if (options.Brightness is int brightness && RkBuiltInEffects.SupportsBrightness(mode))
            ok &= _device.SetBrightnessLevel(BrightnessToLevel(brightness));
        if (options.Speed is int speed && RkBuiltInEffects.SupportsSpeed(mode))
            ok &= _device.SetSpeedLevel(SpeedToLevel(speed) - 1);
        if (options.Colors is { Count: > 0 } colors && RkBuiltInEffects.SupportsColor(mode))
            ok &= colors.Count == 1 ? _device.SetColor(FormatHex(colors[0])) : _device.SetPalette(colors);
        if (options.Mix is bool mix && RkBuiltInEffects.SupportsMix(mode))
            ok &= _device.SetMix(mix);
        return ok;
    }

    private static string FormatHex(RgbColor color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";

    private static int BrightnessToLevel(int brightness) =>
        Math.Clamp((int)Math.Round(Math.Clamp(brightness, 0, 100) / 25.0), 0, 4);

    private static int SpeedToLevel(int speed) =>
        Math.Clamp((Math.Clamp(speed, 1, 10) + 2) / 3, 1, 4);

    private static int LevelToSpeedValue(int zeroBasedLevel)
    {
        int level = Math.Clamp(zeroBasedLevel + 1, 1, 4);
        return level == 4 ? 10 : level * 3 - 1;
    }

    internal void SetActivePreset(string? presetId)
    {
        if (string.Equals(_state.ActivePreset, presetId, StringComparison.Ordinal)) return;
        _state = _state with { ActivePreset = presetId };
    }
}
