using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Rk;

public sealed class RkDriverEntry : IDeviceDriverEntry
{
    public const string LayoutId = "rk-r98-ansi";

    private readonly Func<IReadOnlyList<HidDeviceDescriptor>> _enumerate;
    private readonly Func<HidDeviceDescriptor, KeyboardLayout, (ILightingDevice? Device, string Detail)> _open;

    public RkDriverEntry()
        : this(EnumerateCandidates, OpenDescriptor)
    {
    }

    internal RkDriverEntry(
        Func<IReadOnlyList<HidDeviceDescriptor>> enumerate,
        Func<HidDeviceDescriptor, KeyboardLayout, (ILightingDevice? Device, string Detail)> open)
    {
        _enumerate = enumerate;
        _open = open;
    }

    public string DriverId => RkLightingDevice.Id;
    public string DefaultLayoutId => LayoutId;
    public bool UsesFixedLayout => true;
    public Func<string, bool> InterfacePathFilter => MatchesPath;

    public bool TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail)
    {
        detail = "";
        int added = 0;
        var parts = new List<string>();
        foreach (var descriptor in _enumerate())
        {
            if (!RkIds.Matches(descriptor) && !RkIds.MatchesWireless(descriptor)) continue;
            var (device, message) = _open(descriptor, layout);
            if (!string.IsNullOrEmpty(message)) parts.Add(message);
            if (device == null) continue;
            devices.Add(device);
            added++;
        }
        detail = string.Join("；", parts);
        return added > 0;
    }

    private static IReadOnlyList<HidDeviceDescriptor> EnumerateCandidates()
    {
        var result = new List<HidDeviceDescriptor>();
        result.AddRange(HidEnumerator.Enumerate(RkIds.VendorId));
        result.AddRange(HidEnumerator.Enumerate(RkIds.WirelessVendorId));
        return result;
    }

    private static (ILightingDevice? Device, string Detail) OpenDescriptor(HidDeviceDescriptor descriptor, KeyboardLayout layout)
    {
        if (RkIds.MatchesWireless(descriptor)) return OpenWireless(descriptor, layout, static d => new HidChannel(d));
        var channel = new HidChannel(descriptor);
        if (!channel.Open())
        {
            string error = $"R98 打开失败 Win32={channel.LastError}";
            channel.Dispose();
            return (null, error);
        }
        var key = new DeviceKey($"hid:{descriptor.VendorId:X4}:{descriptor.ProductId:X4}:{descriptor.UsagePage:X4}:{descriptor.InterfaceNumber}");
        var device = new RkLightingDevice(key, channel, layout, descriptor.FeatureReportLength, "RK R98 RGB");
        return (device, $"RK R98 ({descriptor.VendorId:X4}:{descriptor.ProductId:X4})");
    }

    internal static (ILightingDevice? Device, string Detail) OpenWireless(HidDeviceDescriptor descriptor, KeyboardLayout layout, Func<HidDeviceDescriptor, IHidChannel>? openChannel = null)
    {
        var channel = (openChannel ?? (static d => new HidChannel(d)))(descriptor);
        if (!channel.Open())
        {
            string error = $"R98 无线接收器打开失败 Win32={channel.LastError}";
            channel.Dispose();
            return (null, error);
        }
        var transport = new RkWirelessTransport(channel);
        if (!transport.TryIdentify())
        {
            channel.Dispose();
            return (null, $"RK 无线接收器 ({descriptor.VendorId:X4}:{descriptor.ProductId:X4}) 未识别为 R98");
        }
        var key = new DeviceKey($"hid:{descriptor.VendorId:X4}:{descriptor.ProductId:X4}:{descriptor.UsagePage:X4}:{descriptor.InterfaceNumber}");
        var device = RkLightingDevice.CreateWireless(key, channel, layout, "RK R98 RGB（2.4G）");
        return (device, $"RK R98 无线 ({descriptor.VendorId:X4}:{descriptor.ProductId:X4})");
    }

    private static bool MatchesPath(string path) =>
        !string.IsNullOrEmpty(path)
        && ((path.Contains("VID_258A", StringComparison.OrdinalIgnoreCase)
                && path.Contains("PID_0143", StringComparison.OrdinalIgnoreCase))
            || (path.Contains("VID_3554", StringComparison.OrdinalIgnoreCase)
                && path.Contains("PID_FA09", StringComparison.OrdinalIgnoreCase)));
}
