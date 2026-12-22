namespace TopLapRgb.Core;

/// <summary>通用灯光设备运行时契约。协议帧编码与分区降采样由驱动实现封装。</summary>
public interface ILightingDevice : IDisposable
{
    DeviceKey Key { get; }
    string DriverId { get; }
    bool SoftwareStreaming { get; }
    bool Faulted { get; }
    Func<string, bool>? InterfacePathFilter => null;
    bool BeginSoftwareStreaming();
    bool ReenterSoftwareStreaming();
    void StopSoftwareStreaming();
    bool HandBackToFirmware();
    bool SubmitFrame(ReadOnlySpan<LinearRgba> frame);
    IFirmwareController? Firmware => null;
    bool SaveStaticFrame(ReadOnlySpan<LinearRgba> frame, bool persist) => false;
}

/// <summary>可选原始槽位写入接口（用于键位校准 / 未知槽位盲测）。严禁经过硬编码镜像逻辑。</summary>
public interface IRawSlotTestable
{
    int RawFrameSize { get; }
    int RawSlotStride { get; }
    int RawFirstSlotOffset { get; }
    bool TryWriteRawSlotFrame(ReadOnlySpan<byte> rawFrame);
    IReadOnlyDictionary<string, int> GetReferenceKeyMap();
    IReadOnlySet<int> GetReferenceMirrorOffsets();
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
