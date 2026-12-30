namespace TopLapRgb.Core;

public sealed record HardwareCapabilityReport(
    HwCapability Led,
    bool FirmwareSupported,
    bool CanReadCurrent,
    bool CanSwitchMode,
    bool CanWritePersist);

public enum FirmwareColorBehavior
{
    None,
    Single,
    Palette7,
}

public enum FirmwareDirectionKind
{
    None,
    Binary,
    Wave4,
}

/// <summary>固件灯效可调参数；各字段为空表示沿用设备当前值。</summary>
public sealed record FirmwareEffectParams(
    int? Brightness = null,
    int? Speed = null,
    int? Direction = null,
    IReadOnlyList<RgbColor>? Colors = null,
    bool? Mix = null);

public sealed record FirmwarePreset(
    string Id,
    string Name,
    bool IsCustom = false,
    FirmwareColorBehavior ColorBehavior = FirmwareColorBehavior.None,
    bool EditableColor = false,
    bool HasSpeed = false,
    FirmwareDirectionKind DirectionKind = FirmwareDirectionKind.None,
    string? NameEn = null);

public sealed record FirmwareState(
    bool Supported,
    bool CanRead,
    bool CanWritePersist,
    string? ActivePreset,
    IReadOnlyList<FirmwarePreset> Presets,
    FirmwareEffectParams? CurrentParams = null);

public interface IFirmwareController
{
    HardwareCapabilityReport Capabilities { get; }
    FirmwareState State { get; }
    bool SwitchPreset(string presetId, bool persist);
    bool ApplyPreset(string presetId, FirmwareEffectParams? options, bool persist);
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

    public bool ApplyPreset(string presetId, FirmwareEffectParams? options, bool persist) => false;
}
