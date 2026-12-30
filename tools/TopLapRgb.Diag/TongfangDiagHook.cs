using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Diag;

internal static class DeviceGroups
{
    public const string Candidate = "candidate";
    public const string Auxiliary = "auxiliary";
    public const string Other = "other";
}

internal interface IDiagDriverHook
{
    string? DriverId { get; }
    string Classify(HidDeviceDescriptor descriptor);
    string? DeviceNote(HidDeviceDescriptor descriptor, string group);
    string? ProtocolName(HidDeviceDescriptor descriptor);
    EcReport ReadEc(IEcByteReader? ecReader, int address);
    EcLogoReport? ReadEcLogo(IEcByteReader? ecReader);
    ProbeReport RunProbe(IEcByteReader? ecReader);
    int? KeyOffset(string keyId);
}

internal static class DiagDriverHooks
{
    public static IDiagDriverHook Resolve(IReadOnlyList<HidDeviceDescriptor> descriptors) =>
        TongfangDiagHook.Matches(descriptors)
            ? new TongfangDiagHook(descriptors)
            : EmptyDiagDriverHook.Instance;
}

internal sealed class EmptyDiagDriverHook : IDiagDriverHook
{
    public static readonly EmptyDiagDriverHook Instance = new();

    public string? DriverId => null;

    public string Classify(HidDeviceDescriptor descriptor) => DeviceGroups.Other;

    public string? DeviceNote(HidDeviceDescriptor descriptor, string group) => null;

    public string? ProtocolName(HidDeviceDescriptor descriptor) => null;

    public EcReport ReadEc(IEcByteReader? ecReader, int address) => new($"0x{address:X}", false, null, null);

    public EcLogoReport? ReadEcLogo(IEcByteReader? ecReader) => null;

    public ProbeReport RunProbe(IEcByteReader? ecReader) =>
        new(null, false, null, null, null, null, "未检测到匹配的设备驱动", null, null);

    public int? KeyOffset(string keyId) => null;
}

internal sealed class TongfangDiagHook : IDiagDriverHook
{
    public const string DriverIdValue = TongfangLightingDevice.Id;
    private const ushort LampArrayUsagePage = 0x0059;

    private readonly TongfangChannels _channels;
    private readonly HashSet<string> _perKeyPaths;
    private readonly HashSet<string> _auxiliaryPaths;

    internal TongfangDiagHook(IReadOnlyList<HidDeviceDescriptor> descriptors)
    {
        _channels = TongfangChannelInspector.Inspect(descriptors);
        _perKeyPaths = _channels.PerKeyCandidates.Select(d => d.Path).ToHashSet(StringComparer.Ordinal);
        _auxiliaryPaths = _channels.AuxiliaryDevices.Select(d => d.Path).ToHashSet(StringComparer.Ordinal);
    }

    public string? DriverId => DriverIdValue;

    public static bool Matches(IReadOnlyList<HidDeviceDescriptor> descriptors)
    {
        foreach (var d in descriptors)
        {
            if (d.VendorId == TongfangIds.VendorId) return true;
            if (d.UsagePage == TongfangIds.PerKeyUsagePage
                && TongfangIds.IsSupportedFeatureReportLength(d.FeatureReportLength)
                && TongfangIds.IsSupportedOutputReportLength(d.OutputReportLength)) return true;
        }
        return false;
    }

    public string Classify(HidDeviceDescriptor descriptor)
    {
        if (IsAuxiliary(descriptor, _auxiliaryPaths)) return DeviceGroups.Auxiliary;
        if (IsCandidate(descriptor, _perKeyPaths)) return DeviceGroups.Candidate;
        return DeviceGroups.Other;
    }

    public string? ProtocolName(HidDeviceDescriptor d) =>
        d.VendorId == TongfangIds.VendorId
        && d.FeatureReportLength == TongfangIds.FeatureReportLength
        && d.OutputReportLength == TongfangIds.OutputReportLength
            ? "hid_8x65" : null;

    public string? DeviceNote(HidDeviceDescriptor d, string group)
    {
        if (d.UsagePage == LampArrayUsagePage) return "HID LampArray（Windows 动态光效）";
        if (d.VendorId == TongfangIds.VendorId
            && d.ProductId == TongfangIds.FourZoneProductId
            && d.UsagePage == TongfangIds.FourZoneUsagePage)
            return "同方四分区 / 灯带通道";
        return group == DeviceGroups.Other ? ExclusionNote(d) : null;
    }

    public EcReport ReadEc(IEcByteReader? ecReader, int address)
    {
        var reader = ecReader ?? new AcpiDriverEcReader();
        bool readable = reader.TryReadByte(address, out byte value);
        return new EcReport($"0x{address:X}", readable, readable ? $"0x{value:X2}" : null, readable ? (value & 0x04) != 0 : null);
    }

    public EcLogoReport? ReadEcLogo(IEcByteReader? ecReader)
    {
        var reader = ecReader ?? new AcpiDriverEcReader();
        if (!EcLogoDevice.TryReadStatus(reader, out EcLogoStatus status)) return null;
        return new EcLogoReport($"0x{status.ProjectId:X2}", status.Supported, status.Brightness, status.Effect,
            status.BreathingColor, $"0x{status.Red:X2}/0x{status.Green:X2}/0x{status.Blue:X2}");
    }

    public ProbeReport RunProbe(IEcByteReader? ecReader) =>
        RunProbe(_channels, ecReader ?? new AcpiDriverEcReader());

    public int? KeyOffset(string keyId) => TongfangKeyMap.TryGetOffset(keyId, out int offset) ? offset : null;

    private static bool IsAuxiliary(HidDeviceDescriptor d, HashSet<string> auxiliaryPaths) =>
        auxiliaryPaths.Contains(d.Path)
        || (d.VendorId == TongfangIds.VendorId && HidKeyboardScoring.IsLightingAuxiliary(d.ProductId));

    private static bool IsCandidate(HidDeviceDescriptor d, HashSet<string> perKeyPaths) =>
        perKeyPaths.Contains(d.Path) || HidKeyboardScoring.IsFourZoneDevice(d);

    private static string? ExclusionNote(HidDeviceDescriptor d)
    {
        if (d.UsagePage == LampArrayUsagePage) return "HID LampArray（Windows 动态光效）";
        if (d.VendorId != TongfangIds.VendorId) return null;
        string? reason = HidKeyboardScoring.ExclusionReason(d.VendorId, d.ProductId, d.UsagePage,
            d.Usage, d.FeatureReportLength);
        return "同方设备但不满足候选条件：" + (reason ?? "非逐键/4 区候选");
    }

    private static ProbeReport RunProbe(TongfangChannels channels, IEcByteReader ecReader)
    {
        TongfangProbeResult? result = null;
        try
        {
            result = TongfangProbe.Probe(channels: channels, ec: ecReader);
            var capabilities = result.Capabilities;
            var firmware = result.Firmware;
            return new ProbeReport(
                DriverIdValue,
                result.Found,
                result.LedCapability.ToString(),
                new ProbeCapabilities(capabilities.Led.ToString(), capabilities.FirmwareSupported, capabilities.CanReadCurrent,
                    capabilities.CanSwitchMode, capabilities.CanWritePersist),
                new ProbeFirmware(firmware.Supported, firmware.CanRead, firmware.CanWritePersist, firmware.ActivePreset,
                    firmware.Presets.Select(p => new ProbePreset(p.Id, p.Name)).ToArray()),
                result.IteCapabilityByte.HasValue ? $"0x{result.IteCapabilityByte.Value:X2}" : null,
                result.Detail,
                result.Failure,
                null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ProbeReport(DriverIdValue, false, null, null, null, null, "探针执行异常", null, ex.Message);
        }
        finally
        {
            try { result?.Dispose(); } catch { }
        }
    }
}
