using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Rk;

internal static class RkIds
{
    public const ushort VendorId = 0x258A;
    public const ushort ProductId = 0x0143;
    public const ushort ControlFeatureReportLength = 0x208;

    public const ushort WirelessVendorId = 0x3554;
    public const ushort WirelessProductId = 0xFA09;
    public const ushort WirelessUsagePage = 0xFF02;
    public const ushort WirelessUsage = 0x0002;
    public const ushort WirelessReportLength = 0x14;

    public static bool Matches(HidDeviceDescriptor descriptor) =>
        descriptor.VendorId == VendorId
        && descriptor.ProductId == ProductId
        && descriptor.FeatureReportLength >= ControlFeatureReportLength - 1;

    public static bool MatchesWireless(HidDeviceDescriptor descriptor) =>
        descriptor.VendorId == WirelessVendorId
        && descriptor.ProductId == WirelessProductId
        && descriptor.UsagePage == WirelessUsagePage
        && descriptor.Usage == WirelessUsage
        && descriptor.OutputReportLength == WirelessReportLength;
}
