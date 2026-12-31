using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Tongfang;

public sealed class TongfangDriverEntry : IDeviceDriverEntry, IDisposable
{
    private readonly Action<string>? _log;
    private readonly IEcByteReader _ec;
    private readonly Func<IReadOnlyList<HidDeviceDescriptor>> _enumerateHid;
    private readonly Func<HidDeviceDescriptor, IHidChannel>? _openChannel;
    private readonly IDeviceLeaseProvider _leaseProvider;
    private IDeviceLease? _lease;
    private bool _openedOnce;

    public TongfangDriverEntry(Action<string>? log = null, IEcByteReader? ec = null)
        : this(log, ec, null, null, new TongfangDeviceLeaseProvider())
    {
    }

    internal TongfangDriverEntry(Action<string>? log, IEcByteReader? ec,
        Func<IReadOnlyList<HidDeviceDescriptor>>? enumerateHid,
        Func<HidDeviceDescriptor, IHidChannel>? openChannel,
        IDeviceLeaseProvider leaseProvider)
    {
        _log = log;
        _ec = ec ?? new AcpiDriverEcReader();
        _enumerateHid = enumerateHid ?? (() => HidEnumerator.Enumerate(TongfangIds.VendorId));
        _openChannel = openChannel;
        _leaseProvider = leaseProvider;
    }

    public const string DefaultLayout = "tongfang-ansi-101";

    public string DriverId => TongfangLightingDevice.Id;
    public string DefaultLayoutId => DefaultLayout;
    public Func<string, bool> InterfacePathFilter => TongfangHidFilter.Matches;
    public string? LeaseWarning { get; private set; }
    // 同方平台 ACPI 亮度键码：177/178 为降/升，185 为单键循环（0→25→50→75→100→0）。
    public IReadOnlyList<int> KnownAcpiBrightnessKeys { get; } = [177, 178, 185];

    public bool TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail)
    {
        detail = "";
        TongfangChannels? channels = null;
        if (_lease == null)
        {
            channels = TongfangChannelInspector.Inspect(_enumerateHid());
            if (channels.PerKeyCandidates.FirstOrDefault() is { } candidate)
            {
                var candidateKey = new DeviceKey(TongfangDeviceKeyFormat.Format(
                    candidate.VendorId, candidate.ProductId, candidate.UsagePage, candidate.InterfaceNumber));
                var acquired = _leaseProvider.TryAcquire(candidateKey, TimeSpan.FromMilliseconds(200));
                if (!acquired.Succeeded || acquired.Lease == null)
                {
                    LeaseWarning = string.IsNullOrEmpty(acquired.Detail) ? "设备租约获取失败" : acquired.Detail;
                    detail = LeaseWarning;
                    return false;
                }
                _lease = acquired.Lease;
                // 持租约后先按标记做一次强杀自愈，再探测。
                TongfangModeMarker.TrySelfHeal(_log, _openChannel, _enumerateHid);
            }
        }
        var probe = TongfangProbe.Probe(channels: channels, ec: _ec, openChannel: _openChannel, log: _log);
        if (probe.Keyboard is { } keyboard && probe.Channels.PerKeyCandidates.Count > 0)
        {
            _openedOnce = true;
            LeaseWarning = null;
            var descriptor = probe.Channels.PerKeyCandidates[0];
            var key = new DeviceKey(TongfangDeviceKeyFormat.Format(descriptor.VendorId, descriptor.ProductId, descriptor.UsagePage, descriptor.InterfaceNumber));
            devices.Add(new TongfangLightingDevice(layout, keyboard, key, probe.LedCapability, deviceName: descriptor.DeviceName));
            detail = probe.Detail;
            return true;
        }
        detail = probe.Detail + (probe.Failure != null ? "：" + probe.Failure : "");
        probe.Dispose();
        if (!_openedOnce)
        {
            _lease?.Dispose();
            _lease = null;
        }
        return false;
    }

    public void Dispose()
    {
        _lease?.Dispose();
        _lease = null;
    }
}
