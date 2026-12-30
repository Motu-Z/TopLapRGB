namespace TopLapRgb.Core;

public sealed record HardwareCapabilityReport(
    HwCapability Led,
    bool FirmwareSupported,
    bool CanReadCurrent,
    bool CanSwitchMode,
    bool CanWritePersist);

public sealed record FirmwarePreset(string Id, string Name, bool IsCustom = false);

public sealed record FirmwareState(bool Supported, bool CanRead, bool CanWritePersist, string? ActivePreset, IReadOnlyList<FirmwarePreset> Presets);

/// <summary>固件内置灯效的可调参数（档位值从 0 起，Max 为最大档位索引）。</summary>
public sealed record FirmwareTuning(
    bool BrightnessSupported,
    int Brightness,
    int BrightnessMax,
    bool SpeedSupported,
    int Speed,
    int SpeedMax,
    bool ColorSupported = false,
    string? Color = null,
    bool MixSupported = false,
    bool Mix = false)
{
    public static readonly FirmwareTuning Unsupported = new(false, 0, 0, false, 0, 0);
}

public interface IFirmwareController
{
    HardwareCapabilityReport Capabilities { get; }
    FirmwareState State { get; }
    bool SwitchPreset(string presetId, bool persist);
}

/// <summary>固件内置灯效的可调参数控制（亮度 / 速度等），由支持固件参数写入的驱动实现。</summary>
public interface IFirmwareTuning
{
    FirmwareTuning Tuning { get; }
    bool SetBrightness(int level);
    bool SetSpeed(int level);
    bool SetColor(string hexColor);
    bool SetMix(bool enabled);
}

public interface IFirmwareFrameWriter
{
    bool SaveStaticFrame(ReadOnlySpan<byte> frame512, bool persist);
}

public sealed class NullFirmwareController : IFirmwareController
{
    public static readonly NullFirmwareController Instance = new();

    public HardwareCapabilityReport Capabilities { get; } = new(HwCapability.PerKey, false, false, false, false);

    public FirmwareState State { get; } = new(false, false, false, null, Array.Empty<FirmwarePreset>());

    public bool SwitchPreset(string presetId, bool persist) => false;
}
