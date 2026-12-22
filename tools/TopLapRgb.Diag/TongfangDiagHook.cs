using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Diag;

internal static class TongfangDiagHook
{
    public const string DriverId = "tongfang";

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

    public static TongfangChannels Inspect(IReadOnlyList<HidDeviceDescriptor> descriptors) =>
        TongfangChannelInspector.Inspect(descriptors);

    public static string? ProtocolName(HidDeviceDescriptor d) =>
        d.VendorId == TongfangIds.VendorId
        && d.FeatureReportLength == TongfangIds.FeatureReportLength
        && d.OutputReportLength == TongfangIds.OutputReportLength
            ? "hid_8x65" : null;

    public static bool IsAuxiliary(HidDeviceDescriptor d, HashSet<string> auxiliaryPaths) =>
        auxiliaryPaths.Contains(d.Path)
        || (d.VendorId == TongfangIds.VendorId && HidKeyboardScoring.IsLightingAuxiliary(d.ProductId));

    public static bool IsCandidate(HidDeviceDescriptor d, HashSet<string> perKeyPaths) =>
        perKeyPaths.Contains(d.Path) || HidKeyboardScoring.IsFourZoneDevice(d);

    private const ushort LampArrayUsagePage = 0x0059;

    public static string? DeviceNote(HidDeviceDescriptor d, string group)
    {
        if (d.UsagePage == LampArrayUsagePage) return "HID LampArray（Windows 动态光效）";
        if (d.VendorId == TongfangIds.VendorId
            && d.ProductId == TongfangIds.FourZoneProductId
            && d.UsagePage == TongfangIds.FourZoneUsagePage)
            return "同方四分区 / 灯带通道";
        return group == "other" ? ExclusionNote(d) : null;
    }

    public static string? ExclusionNote(HidDeviceDescriptor d)
    {
        if (d.UsagePage == LampArrayUsagePage) return "HID LampArray（Windows 动态光效）";
        if (d.VendorId != TongfangIds.VendorId) return null;
        string? reason = HidKeyboardScoring.ExclusionReason(d.VendorId, d.ProductId, d.UsagePage,
            d.Usage, d.FeatureReportLength);
        return "同方设备但不满足候选条件：" + (reason ?? "非逐键/4 区候选");
    }

    public static int? KeyOffset(string keyId) => TongfangKeyMap.TryGetOffset(keyId, out int offset) ? offset : null;

    public static ProbeReport RunProbe(TongfangChannels channels, IEcByteReader ecReader)
    {
        TongfangProbeResult? result = null;
        try
        {
            result = TongfangProbe.Probe(channels: channels, ec: ecReader);
            var capabilities = result.Capabilities;
            var firmware = result.Firmware;
            return new ProbeReport(
                DriverId,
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
            return new ProbeReport(DriverId, false, null, null, null, null, "探针执行异常", null, ex.Message);
        }
        finally
        {
            try { result?.Dispose(); } catch { }
        }
    }
}
