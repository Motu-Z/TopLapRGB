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

public sealed record HardwareRecoveryResult(ILightingDevice Device);

public interface IDeviceDriverEntry
{
    string DriverId { get; }
    string DefaultLayoutId { get; }
    Func<string, bool> InterfacePathFilter { get; }
    string? LeaseWarning => null;
    bool TryOpen(KeyboardLayout layout, out ILightingDevice? device, out string detail);
}
