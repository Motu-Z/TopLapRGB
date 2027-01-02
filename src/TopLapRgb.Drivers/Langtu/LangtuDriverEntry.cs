using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Langtu;

public sealed class LangtuDriverEntry : IDeviceDriverEntry, IDisposable
{
    public const string LayoutId = "langtu-t98";

    private readonly Func<IReadOnlyList<HidDeviceDescriptor>> _enumerate;
    private readonly Func<HidDeviceDescriptor, KeyboardLayout, (ILightingDevice? Device, string Detail)> _open;
    private readonly IDeviceLeaseProvider _leaseProvider;
    private readonly object _leaseGate = new();
    private readonly Dictionary<string, IDeviceLease> _leases = new(StringComparer.Ordinal);

    public LangtuDriverEntry()
        : this(() => HidEnumerator.Enumerate(LangtuIds.VendorId), OpenDescriptor, new HidDeviceLeaseProvider(LangtuIds.VendorId))
    {
    }

    internal LangtuDriverEntry(
        Func<IReadOnlyList<HidDeviceDescriptor>> enumerate,
        Func<HidDeviceDescriptor, KeyboardLayout, (ILightingDevice? Device, string Detail)> open,
        IDeviceLeaseProvider? leaseProvider = null)
    {
        _enumerate = enumerate;
        _open = open;
        _leaseProvider = leaseProvider ?? new HidDeviceLeaseProvider(LangtuIds.VendorId);
    }

    public string DriverId => LangtuLightingDevice.Id;
    public string DefaultLayoutId => LayoutId;
    public bool UsesFixedLayout => true;
    public Func<string, bool> InterfacePathFilter => MatchesPath;
    public string? LeaseWarning { get; private set; }

    public bool TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail)
    {
        detail = "";
        LeaseWarning = null;
        int added = 0;
        var parts = new List<string>();
        foreach (var descriptor in _enumerate())
        {
            if (!LangtuIds.Matches(descriptor)) continue;
            if (!EnsureLease(descriptor, out string? leaseDetail))
            {
                LeaseWarning = leaseDetail;
                parts.Add(leaseDetail ?? "设备租约获取失败");
                continue;
            }
            var (device, message) = _open(descriptor, layout);
            if (!string.IsNullOrEmpty(message)) parts.Add(message);
            if (device == null) continue;
            devices.Add(device);
            added++;
        }
        detail = string.Join("；", parts);
        return added > 0;
    }

    public void Dispose()
    {
        lock (_leaseGate)
        {
            foreach (var lease in _leases.Values)
            {
                try { lease.Dispose(); } catch { }
            }
            _leases.Clear();
        }
    }

    private bool EnsureLease(HidDeviceDescriptor descriptor, out string? detail)
    {
        detail = null;
        string leaseKey = HidDeviceKeyFormat.Format(descriptor.VendorId, descriptor.ProductId, descriptor.UsagePage, descriptor.InterfaceNumber);
        lock (_leaseGate)
        {
            if (_leases.TryGetValue(leaseKey, out var held) && held.IsHeld) return true;
            var acquired = _leaseProvider.TryAcquire(new DeviceKey(leaseKey), TimeSpan.FromMilliseconds(200));
            if (!acquired.Succeeded || acquired.Lease == null)
            {
                detail = string.IsNullOrEmpty(acquired.Detail) ? "设备租约获取失败" : acquired.Detail;
                return false;
            }
            _leases[leaseKey] = acquired.Lease;
            return true;
        }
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
        var key = new DeviceKey(HidDeviceKeyFormat.Format(descriptor.VendorId, descriptor.ProductId, descriptor.UsagePage, descriptor.InterfaceNumber));
        var device = new LangtuLightingDevice(key, channel, layout, descriptor.OutputReportLength, descriptor.DeviceName);
        return (device, $"LANGTU T98 ({descriptor.VendorId:X4}:{descriptor.ProductId:X4})");
    }

    private static bool MatchesPath(string path) =>
        !string.IsNullOrEmpty(path)
        && path.Contains("VID_1A2C", StringComparison.OrdinalIgnoreCase)
        && (path.Contains("PID_8FFF", StringComparison.OrdinalIgnoreCase) || path.Contains("PID_A047", StringComparison.OrdinalIgnoreCase));
}
