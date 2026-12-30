using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Langtu;

public sealed class LangtuDriverEntry : IDeviceDriverEntry
{
    public const string LayoutId = "langtu-t98";

    private readonly Func<IReadOnlyList<HidDeviceDescriptor>> _enumerate;
    private readonly Func<HidDeviceDescriptor, KeyboardLayout, (ILightingDevice? Device, string Detail)> _open;

    public LangtuDriverEntry()
        : this(() => HidEnumerator.Enumerate(LangtuIds.VendorId), OpenDescriptor)
    {
    }

    internal LangtuDriverEntry(
        Func<IReadOnlyList<HidDeviceDescriptor>> enumerate,
        Func<HidDeviceDescriptor, KeyboardLayout, (ILightingDevice? Device, string Detail)> open)
    {
        _enumerate = enumerate;
        _open = open;
    }

    public string DriverId => LangtuLightingDevice.Id;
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
            if (!LangtuIds.Matches(descriptor)) continue;
            var (device, message) = _open(descriptor, layout);
            if (!string.IsNullOrEmpty(message)) parts.Add(message);
            if (device == null) continue;
            devices.Add(device);
            added++;
        }
        detail = string.Join("；", parts);
        return added > 0;
    }

    private static (ILightingDevice? Device, string Detail) OpenDescriptor(HidDeviceDescriptor descriptor, KeyboardLayout layout)
    {
        var channel = new HidChannel(descriptor);
        if (!channel.Open())
        {
            string error = $"T98 打开失败 Win32={channel.LastError}";
            channel.Dispose();
            return (null, error);
        }
        var key = new DeviceKey($"hid:{descriptor.VendorId:X4}:{descriptor.ProductId:X4}:{descriptor.UsagePage:X4}:{descriptor.InterfaceNumber}");
        var device = new LangtuLightingDevice(key, channel, layout, descriptor.OutputReportLength, descriptor.DeviceName);
        return (device, $"LANGTU T98 ({descriptor.VendorId:X4}:{descriptor.ProductId:X4})");
    }

    private static bool MatchesPath(string path) =>
        !string.IsNullOrEmpty(path)
        && path.Contains("VID_1A2C", StringComparison.OrdinalIgnoreCase)
        && (path.Contains("PID_8FFF", StringComparison.OrdinalIgnoreCase) || path.Contains("PID_A047", StringComparison.OrdinalIgnoreCase));
}
