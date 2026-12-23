namespace TopLapRgb.Core;

public enum AuxiliaryLightingKind
{
    None,
    LightBar,
    LightStrip,
    LampArray,
}

/// <summary>主键盘规格与可选辅助分区（灯带/灯条/点阵）。</summary>
public sealed record LightingDeviceCapabilities(
    HwCapability Primary,
    int AuxiliaryZoneCount = 0,
    AuxiliaryLightingKind AuxiliaryKind = AuxiliaryLightingKind.None)
{
    public static LightingDeviceCapabilities PerKey { get; } = new(HwCapability.PerKey);
    public static LightingDeviceCapabilities FourZone { get; } = new(HwCapability.FourZone);
    public static LightingDeviceCapabilities OneZone { get; } = new(HwCapability.OneZone);

    public static LightingDeviceCapabilities For(HwCapability primary) => primary switch
    {
        HwCapability.FourZone => FourZone,
        HwCapability.OneZone => OneZone,
        _ => PerKey,
    };
}

/// <summary>通用灯光设备运行时契约。协议帧编码与分区降采样由驱动实现封装。</summary>
public interface ILightingDevice : IDisposable
{
    DeviceKey Key { get; }
    string DriverId { get; }
    bool SoftwareStreaming { get; }
    bool Faulted { get; }
    LightingDeviceCapabilities Capabilities => LightingDeviceCapabilities.PerKey;
    Func<string, bool>? InterfacePathFilter => null;
    bool BeginSoftwareStreaming();
    bool ReenterSoftwareStreaming();
    void StopSoftwareStreaming();
    bool HandBackToFirmware();
    bool HandBackBestEffort() => false;
    bool SubmitFrame(ReadOnlySpan<LinearRgba> frame);
    IFirmwareController? Firmware => null;
    bool SaveStaticFrame(ReadOnlySpan<LinearRgba> frame, bool persist) => false;
    void ApplyKeyOverrides(IReadOnlyDictionary<string, int> overrides) { }
}

/// <summary>可选原始槽位写入接口（用于键位校准 / 未知槽位盲测）。严禁经过硬编码镜像逻辑。</summary>
public interface IRawSlotTestable
{
    int RawFrameSize { get; }
    int RawSlotStride { get; }
    int RawFirstSlotOffset { get; }
    byte? FirmwareVersion => null;
    bool TryWriteRawSlotFrame(ReadOnlySpan<byte> rawFrame);
    IReadOnlyDictionary<string, int> GetReferenceKeyMap();
    IReadOnlySet<int> GetReferenceMirrorOffsets();
    IReadOnlyDictionary<string, int> GetKeyMapForLayout(KeyboardLayout layout) => GetReferenceKeyMap();
    IReadOnlySet<int> GetMirrorOffsetsForLayout(KeyboardLayout layout) => GetReferenceMirrorOffsets();
}

public sealed record HardwareRecoveryResult(ILightingDevice Device);

public interface IDeviceDriverEntry
{
    string DriverId { get; }
    string DefaultLayoutId { get; }
    Func<string, bool> InterfacePathFilter { get; }
    string? LeaseWarning => null;
    bool TryOpen(KeyboardLayout layout, out ILightingDevice? device, out string detail);
}
