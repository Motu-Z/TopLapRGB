namespace TopLapRgb.Core;

public sealed record HardwareCapabilityReport(
    HwCapability Led,
    bool FirmwareSupported,
    bool CanReadCurrent,
    bool CanSwitchMode,
    bool CanWritePersist);

public sealed record FirmwarePreset(string Id, string Name, bool IsCustom = false);

public sealed record FirmwareState(bool Supported, bool CanRead, bool CanWritePersist, string? ActivePreset, IReadOnlyList<FirmwarePreset> Presets);

public interface IFirmwareController
{
    HardwareCapabilityReport Capabilities { get; }
    FirmwareState State { get; }
    bool SwitchPreset(string presetId, bool persist);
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
