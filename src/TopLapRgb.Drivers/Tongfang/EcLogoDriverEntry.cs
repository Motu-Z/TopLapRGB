using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>机械革命苍龙/耀世（X6 主板）EC Logo 驱动入口：工程 ID 0x1A 且 Logo 支持位为 1 时挂载，独立持有设备租约。</summary>
public sealed class EcLogoDriverEntry : IDeviceDriverEntry, IDisposable
{
    private readonly IEcByteAccess _ec;
    private readonly IDeviceLeaseProvider _leaseProvider;
    private IDeviceLease? _lease;

    public EcLogoDriverEntry() : this(new AcpiDriverEcReader())
    {
    }

    public EcLogoDriverEntry(IEcByteAccess ec)
        : this(ec, new TongfangDeviceLeaseProvider())
    {
    }

    internal EcLogoDriverEntry(IEcByteAccess ec, IDeviceLeaseProvider leaseProvider)
    {
        _ec = ec;
        _leaseProvider = leaseProvider;
    }

    public string DriverId => EcLogoDevice.Id;
    public string DefaultLayoutId => "generic-ansi-104";
    public Func<string, bool> InterfacePathFilter => static _ => false;
    public string? LeaseWarning { get; private set; }

    public bool TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail)
    {
        detail = "";
        if (!_ec.TryReadByte(EcLogoProtocol.ProjectIdAddress, out byte project) || project != EcLogoProtocol.ExpectedProjectId)
            return false;
        if (!_ec.TryReadByte(EcLogoProtocol.RegControl, out byte control) || (control & EcLogoProtocol.ControlSupportBit) == 0)
            return false;
        if (_lease == null)
        {
            var acquired = _leaseProvider.TryAcquire(new DeviceKey(EcLogoDevice.KeyValue), TimeSpan.FromMilliseconds(200));
            if (!acquired.Succeeded || acquired.Lease == null)
            {
                LeaseWarning = string.IsNullOrEmpty(acquired.Detail) ? "设备租约获取失败" : acquired.Detail;
                detail = LeaseWarning;
                return false;
            }
            _lease = acquired.Lease;
        }
        LeaseWarning = null;
        devices.Add(new EcLogoDevice(_ec, new DeviceKey(EcLogoDevice.KeyValue)));
        detail = $"EC Logo（X6 主板 · 亮度档 {(control & EcLogoProtocol.BrightnessMask) >> 5}）";
        return true;
    }

    public void Dispose()
    {
        _lease?.Dispose();
        _lease = null;
    }
}
