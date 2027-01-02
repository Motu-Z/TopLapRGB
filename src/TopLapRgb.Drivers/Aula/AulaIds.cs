using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Aula;

/// <summary>外接 AULA WIN 60 SE（光子互联 PhotonLink，HID 厂商页 0xFF00/0x0001，MI_02）。</summary>
internal static class AulaIds
{
    public const ushort VendorId = 0x38A6;
    public const ushort ProductId = 0x291A;
    public const ushort UsagePage = 0xFF00;
    public const ushort Usage = 0x0001;

    public static bool Matches(HidDeviceDescriptor descriptor) =>
        descriptor.VendorId == VendorId
        && descriptor.ProductId == ProductId
        && descriptor.UsagePage == UsagePage
        && descriptor.Usage == Usage;
}
