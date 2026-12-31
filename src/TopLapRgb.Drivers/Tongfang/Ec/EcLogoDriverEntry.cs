using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>同方 EC Logo 驱动入口：按项目码、0x7AB 能力位与逐键 HID 兜底判定并排除键盘共用通道机型，独立持有设备租约。</summary>
public sealed class EcLogoDriverEntry : IDeviceDriverEntry, IDisposable
{
    private readonly IEcByteAccess _ec;
    private readonly IDeviceLeaseProvider _leaseProvider;
    private readonly Func<IReadOnlyList<HidDeviceDescriptor>> _enumerateHid;
    private readonly Func<HidDeviceDescriptor, IteAuxChannel> _auxChannelFactory;
    private IDeviceLease? _lease;

    public EcLogoDriverEntry() : this(new AcpiDriverEcReader())
    {
    }

    public EcLogoDriverEntry(IEcByteAccess ec)
        : this(ec, new TongfangDeviceLeaseProvider())
    {
    }

    internal EcLogoDriverEntry(IEcByteAccess ec, IDeviceLeaseProvider leaseProvider,
        Func<IReadOnlyList<HidDeviceDescriptor>>? enumerateHid = null,
        Func<HidDeviceDescriptor, IteAuxChannel>? auxChannelFactory = null)
    {
        _ec = ec;
        _leaseProvider = leaseProvider;
        _enumerateHid = enumerateHid ?? (() => HidEnumerator.Enumerate(TongfangIds.VendorId));
        _auxChannelFactory = auxChannelFactory ?? (descriptor => new IteAuxChannel(() => new HidChannel(descriptor)));
    }

    public string DriverId => EcLogoDevice.Id;
    public string DefaultLayoutId => "generic-ansi-104";
    public Func<string, bool> InterfacePathFilter => static _ => false;
    public string? LeaseWarning { get; private set; }

    public bool TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail)
    {
        detail = "";
        if (!_ec.TryReadByte(EcLogoProtocol.ProjectIdAddress, out byte project)
            || !_ec.TryReadByte(EcLogoProtocol.RegControl, out byte control)
            || !_ec.TryReadByte(EcLogoProtocol.RegApply, out byte apply))
            return false;
        if ((apply & EcLogoProtocol.ApplicationWhiteKeyboardBit) != 0)
            return false;

        IReadOnlyList<HidDeviceDescriptor>? hidDescriptors = null;
        IReadOnlyList<HidDeviceDescriptor> HidDescriptors() => hidDescriptors ??= _enumerateHid();
        bool? perKeyPresent = null;
        bool HasPerKeyHid()
        {
            perKeyPresent ??= HidDescriptors().Any(HidKeyboardScoring.IsPerKeyCandidate);
            return perKeyPresent.Value;
        }

        if (_ec.TryReadByte(EcLogoProtocol.RegKeyboardSupport, out byte keyboardSupport)
            && (keyboardSupport & EcLogoProtocol.SingleZoneKeyboardBit) != 0
            && !HasPerKeyHid())
            return false;

        if ((control & EcLogoProtocol.ControlSupportBit) == 0
            && IteAuxDriverEntry.HasUsbLogoEvidence(_ec, HidDescriptors(), _auxChannelFactory))
            return false;

        bool experimental = false;
        string source;
        if (project is EcLogoProtocol.ProjectId19 or EcLogoProtocol.ExpectedProjectId)
        {
            if (project == EcLogoProtocol.ProjectId19)
            {
                experimental = true;
                source = "项目码 0x19";
            }
            else
            {
                source = "X6 主板";
            }
        }
        else if ((control & EcLogoProtocol.ControlSupportBit) != 0)
        {
            source = "0x7AB 能力位";
        }
        else if (HasPerKeyHid())
        {
            experimental = true;
            source = "逐键 HID 兜底";
        }
        else
        {
            return false;
        }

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
        int brightness = (control & EcLogoProtocol.BrightnessMask) >> 5;
        detail = experimental
            ? $"EC Accent（{source} · experimental，待真机验收 · 亮度档 {brightness}）"
            : $"EC Accent（{source} · 亮度档 {brightness}）";
        return true;
    }

    public void Dispose()
    {
        _lease?.Dispose();
        _lease = null;
    }
}
