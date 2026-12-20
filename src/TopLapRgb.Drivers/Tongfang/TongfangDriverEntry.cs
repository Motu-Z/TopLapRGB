using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

public sealed class TongfangDriverEntry : IDeviceDriverEntry, IDisposable
{
    private readonly Action<string>? _log;
    private readonly IEcByteReader _ec;
    private TongfangDeviceLease? _lease;
    private bool _openedOnce;

    public TongfangDriverEntry(Action<string>? log = null, IEcByteReader? ec = null)
    {
        _log = log;
        _ec = ec ?? new AcpiDriverEcReader();
    }

    public const string DefaultLayout = "tongfang-ansi-101";

    public string DriverId => TongfangLightingDevice.Id;
    public string DefaultLayoutId => DefaultLayout;
    public Func<string, bool> InterfacePathFilter => TongfangHidFilter.Matches;
    public string? LeaseWarning { get; private set; }

    public bool TryOpen(KeyboardLayout layout, out ILightingDevice? device, out string detail)
    {
        device = null;
        detail = "";
        if (_lease == null)
        {
            if (!TongfangDeviceLease.TryAcquire(TongfangDeviceLeaseProvider.LegacyLeaseName, TimeSpan.FromMilliseconds(200), out _lease, out string leaseMessage))
            {
                LeaseWarning = leaseMessage;
                detail = leaseMessage;
                return false;
            }
            // 持租约后先按标记做一次强杀自愈，再探测。
            TongfangModeMarker.TrySelfHeal(_log);
        }
        var probe = TongfangProbe.Probe(ec: _ec, log: _log);
        if (probe.Keyboard is { } keyboard && probe.Channels.PerKeyCandidates.Count > 0)
        {
            _openedOnce = true;
            LeaseWarning = null;
            var descriptor = probe.Channels.PerKeyCandidates[0];
            var key = new DeviceKey(TongfangDeviceKeyFormat.Format(descriptor.VendorId, descriptor.ProductId, descriptor.UsagePage, descriptor.InterfaceNumber));
            device = new TongfangLightingDevice(layout, keyboard, key, probe.LedCapability);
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
