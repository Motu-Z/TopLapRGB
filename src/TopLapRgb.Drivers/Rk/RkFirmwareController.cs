using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Rk;

/// <summary>RK R98 固件预设控制器：预设对应固件内置灯效，切换时写 0x80 配置块模式字节。</summary>
internal sealed class RkFirmwareController : IFirmwareController, IFirmwareTuning
{
    private readonly RkLightingDevice _device;
    private volatile FirmwareState _state = new(true, false, false, null, RkBuiltInEffects.Presets);
    private readonly HardwareCapabilityReport _capabilities = new(HwCapability.PerKey, true, false, true, false);

    public RkFirmwareController(RkLightingDevice device) => _device = device;

    public HardwareCapabilityReport Capabilities => _capabilities;
    public FirmwareState State => _state;
    public FirmwareTuning Tuning => _device.TryGetTuning(out FirmwareTuning tuning) ? tuning : FirmwareTuning.Unsupported;

    public bool SwitchPreset(string presetId, bool persist)
    {
        if (persist) return false;
        if (!RkBuiltInEffects.TryGetMode(presetId, out byte mode)) return false;
        return _device.SwitchBuiltInMode(mode, presetId);
    }

    public bool SetBrightness(int level) => _device.SetBrightnessLevel(level);

    public bool SetSpeed(int level) => _device.SetSpeedLevel(level);

    public bool SetColor(string hexColor) => _device.SetColor(hexColor);

    public bool SetMix(bool enabled) => _device.SetMix(enabled);

    internal void SetActivePreset(string? presetId)
    {
        if (string.Equals(_state.ActivePreset, presetId, StringComparison.Ordinal)) return;
        _state = _state with { ActivePreset = presetId };
    }
}
