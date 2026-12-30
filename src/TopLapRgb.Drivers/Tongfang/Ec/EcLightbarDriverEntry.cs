using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>同方 EC 直控灯带入口：无 USB 048D:7001 且 EC 1893 bit6 / 1934 bit4 置位时挂载。</summary>
public sealed class EcLightbarDriverEntry : IDeviceDriverEntry, IDisposable
{
    private readonly IEcByteAccess _ec;
    private readonly IDeviceLeaseProvider _leaseProvider;
    private readonly Func<IReadOnlyList<HidDeviceDescriptor>> _enumerate;
    private IDeviceLease? _lease;

    public EcLightbarDriverEntry() : this(new AcpiDriverEcReader())
    {
    }

    public EcLightbarDriverEntry(IEcByteAccess ec)
        : this(ec, new TongfangDeviceLeaseProvider())
    {
    }

    internal EcLightbarDriverEntry(IEcByteAccess ec, IDeviceLeaseProvider leaseProvider,
        Func<IReadOnlyList<HidDeviceDescriptor>>? enumerate = null)
    {
        _ec = ec;
        _leaseProvider = leaseProvider;
        _enumerate = enumerate ?? (() => HidEnumerator.Enumerate(TongfangIds.VendorId));
    }

    public string DriverId => EcLightbarDevice.Id;
    public string DefaultLayoutId => "generic-ansi-104";
    public Func<string, bool> InterfacePathFilter => static _ => false;
    public string? LeaseWarning { get; private set; }

    public bool TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail)
    {
        detail = "";
        foreach (var descriptor in _enumerate())
        {
            if (descriptor.VendorId == TongfangIds.VendorId && descriptor.ProductId == TongfangIds.LightbarProductId)
                return false;
        }
        if (!_ec.TryReadByte(EcLightbarProtocol.SupportAcAddress, out byte acSupport)
            || !_ec.TryReadByte(EcLightbarProtocol.SupportDcAddress, out byte dcSupport))
            return false;
        if (!EcLightbarProtocol.IsSupported(acSupport, dcSupport))
            return false;

        if (_lease == null)
        {
            var acquired = _leaseProvider.TryAcquire(new DeviceKey(EcLightbarDevice.KeyValue), TimeSpan.FromMilliseconds(200));
            if (!acquired.Succeeded || acquired.Lease == null)
            {
                LeaseWarning = string.IsNullOrEmpty(acquired.Detail) ? "设备租约获取失败" : acquired.Detail;
                detail = LeaseWarning;
                return false;
            }
            _lease = acquired.Lease;
        }
        LeaseWarning = null;
        devices.Add(new EcLightbarDevice(_ec, new DeviceKey(EcLightbarDevice.KeyValue)));
        detail = $"EC 直控灯带（experimental，待真机验收 · 1893=0x{acSupport:X2} 1934=0x{dcSupport:X2}）";
        return true;
    }

    public void Dispose()
    {
        _lease?.Dispose();
        _lease = null;
    }
}
