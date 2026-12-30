using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>
/// 同方 EC 单区 RGB 键盘入口：存在任意逐键 / 四区 HID 候选时拒绝；EC 0x766 bit2 置位才挂载。
/// 与 EC Logo 共用 0x78C / 0x767 / 0x769–0x76B / 0x7C5，挂载条件互为排他。
/// </summary>
public sealed class EcSingleZoneKeyboardDriverEntry : IDeviceDriverEntry, IDisposable
{
    private const string ExperimentalTag = "experimental（待真机验收，无声明表纠偏）";

    private readonly IEcByteAccess _ec;
    private readonly IDeviceLeaseProvider _leaseProvider;
    private readonly Func<IReadOnlyList<HidDeviceDescriptor>> _enumerateHid;
    private IDeviceLease? _lease;

    public EcSingleZoneKeyboardDriverEntry() : this(new AcpiDriverEcReader())
    {
    }

    public EcSingleZoneKeyboardDriverEntry(IEcByteAccess ec)
        : this(ec, new TongfangDeviceLeaseProvider())
    {
    }

    internal EcSingleZoneKeyboardDriverEntry(IEcByteAccess ec, IDeviceLeaseProvider leaseProvider,
        Func<IReadOnlyList<HidDeviceDescriptor>>? enumerateHid = null)
    {
        _ec = ec;
        _leaseProvider = leaseProvider;
        _enumerateHid = enumerateHid ?? (() => HidEnumerator.Enumerate(TongfangIds.VendorId));
    }

    public string DriverId => EcSingleZoneKeyboardDevice.Id;
    public string DefaultLayoutId => "generic-ansi-104";
    public Func<string, bool> InterfacePathFilter => static _ => false;
    public string? LeaseWarning { get; private set; }

    public bool TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail)
    {
        detail = "";
        foreach (HidDeviceDescriptor descriptor in _enumerateHid())
        {
            if (HidKeyboardScoring.IsPerKeyCandidate(descriptor) || IsFourZoneHid(descriptor))
                return false;
        }
        if (!_ec.TryReadByte(EcSingleZoneKeyboardProtocol.RegKeyboardSupport, out byte support)
            || (support & EcSingleZoneKeyboardProtocol.SingleZoneBit) == 0)
            return false;

        if (_lease == null)
        {
            var acquired = _leaseProvider.TryAcquire(new DeviceKey(EcSingleZoneKeyboardDevice.KeyValue), TimeSpan.FromMilliseconds(200));
            if (!acquired.Succeeded || acquired.Lease == null)
            {
                LeaseWarning = string.IsNullOrEmpty(acquired.Detail) ? "设备租约获取失败" : acquired.Detail;
                detail = LeaseWarning;
                return false;
            }
            _lease = acquired.Lease;
        }
        LeaseWarning = null;
        devices.Add(new EcSingleZoneKeyboardDevice(_ec, new DeviceKey(EcSingleZoneKeyboardDevice.KeyValue)));
        detail = $"EC 单区键盘（0x766 bit2=1 · {ExperimentalTag}）";
        return true;
    }

    private static bool IsFourZoneHid(HidDeviceDescriptor d) =>
        HidKeyboardScoring.IsFourZoneDevice(d)
        || (d.VendorId == TongfangIds.VendorId && d.ProductId == TongfangIds.FourZoneProductId);

    public void Dispose()
    {
        _lease?.Dispose();
        _lease = null;
    }
}
