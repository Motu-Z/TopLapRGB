using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Langtu;

internal static class LangtuIds
{
    public const ushort VendorId = 0x1A2C;
    public const ushort WiredProductId = 0xA047;
    public const ushort ReceiverProductId = 0x8FFF;
    public const ushort UsagePage = 0xFF02;
    public const ushort Usage = 0x0002;

    public static bool Matches(HidDeviceDescriptor descriptor) =>
        descriptor.VendorId == VendorId
        && (descriptor.ProductId == WiredProductId || descriptor.ProductId == ReceiverProductId)
        && descriptor.UsagePage == UsagePage
        && descriptor.Usage == Usage;
}
