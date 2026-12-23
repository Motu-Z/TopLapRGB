using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Platform.Windows.LampArray;

/// <summary>标准 HID LampArray（0x0059/0x0001）通用驱动入口，不新增厂商工程。</summary>
public sealed class LampArrayDriverEntry : IDeviceDriverEntry
{
    private readonly Func<IReadOnlyList<HidDeviceDescriptor>> _enumerate;
    private readonly Func<HidDeviceDescriptor, (ILightingDevice? Device, string Detail)> _open;
    private readonly object _filterGate = new();
    private readonly List<string> _pathTokens = [];

    public LampArrayDriverEntry()
        : this(() => HidEnumerator.Enumerate(), OpenDescriptor)
    {
    }

    internal LampArrayDriverEntry(
        Func<IReadOnlyList<HidDeviceDescriptor>> enumerate,
        Func<HidDeviceDescriptor, (ILightingDevice? Device, string Detail)> open)
    {
        _enumerate = enumerate;
        _open = open;
    }

    public string DriverId => HidLampArrayDevice.Id;
    public string DefaultLayoutId => "generic-ansi-104";
    public Func<string, bool> InterfacePathFilter => MatchesPath;

    public bool TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail)
    {
        detail = "";
        int added = 0;
        var parts = new List<string>();
        foreach (var descriptor in _enumerate())
        {
            if (!LampArrayProtocol.Matches(descriptor)) continue;
            RegisterPathToken(descriptor);
            var (device, message) = _open(descriptor);
            if (!string.IsNullOrEmpty(message)) parts.Add(message);
            if (device == null) continue;
            devices.Add(device);
            added++;
        }
        detail = string.Join("；", parts);
        return added > 0;
    }

    private static (ILightingDevice? Device, string Detail) OpenDescriptor(HidDeviceDescriptor descriptor)
    {
        bool ok = HidLampArrayDevice.TryOpen(descriptor, out HidLampArrayDevice? device, out string detail);
        return ok ? (device, detail) : (null, detail);
    }

    private void RegisterPathToken(HidDeviceDescriptor descriptor)
    {
        string token = $"VID_{descriptor.VendorId:X4}&PID_{descriptor.ProductId:X4}";
        lock (_filterGate)
        {
            foreach (string existing in _pathTokens)
                if (string.Equals(existing, token, StringComparison.OrdinalIgnoreCase)) return;
            _pathTokens.Add(token);
        }
    }

    private bool MatchesPath(string path)
    {
        lock (_filterGate)
        {
            foreach (string token in _pathTokens)
                if (path.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
