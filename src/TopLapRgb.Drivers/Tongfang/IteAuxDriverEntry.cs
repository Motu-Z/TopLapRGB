using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>EC 0x74C（配合 0x7CA bit0 决定 4/6 位掩码）读取 BIOS 项目码名（如 IDX/IDZ）。</summary>
internal static class IteBiosProject
{
    public const int Address = 1868;
    public const int ExtendedMaskAddress = 1994;

    private static readonly string[] Names =
    [
        "IDR", "IDX", "IDV", "IDO", "IDP", "IDS", "IDY", "IDW", "IDM",
        "IDE", "IDN", "IDZ", "IDXQ", "IDQ", "IDO3", "ID1", "ID2",
    ];

    public static string? Read(IEcByteReader ec)
    {
        if (!ec.TryReadByte(Address, out byte raw)) return null;
        int mask = ec.TryReadByte(ExtendedMaskAddress, out byte extended) && (extended & 0x01) != 0 ? 0x3F : 0x0F;
        int index = raw & mask;
        return index >= 0 && index < Names.Length ? Names[index] : null;
    }
}

/// <summary>同方 ITE 7001/7000 USB 辅助灯（灯带 / Logo）原厂效果直控入口：按能力字节与设备证据挂载。</summary>
public sealed class IteAuxDriverEntry : IDeviceDriverEntry, IDisposable
{
    public const string Id = "tongfang-ite-aux";
    private const string DefaultLayout = "generic-ansi-104";

    private readonly Func<IReadOnlyList<HidDeviceDescriptor>> _enumerate;
    private readonly Func<HidDeviceDescriptor, IteAuxChannel> _channelFactory;
    private readonly IEcByteReader _ec;
    private readonly IDeviceLeaseProvider _leaseProvider;
    private readonly Action<string>? _log;
    private readonly Dictionary<string, IDeviceLease> _leases = new(StringComparer.Ordinal);

    public IteAuxDriverEntry(Action<string>? log = null)
        : this(
            () => HidEnumerator.Enumerate(TongfangIds.VendorId),
            descriptor => new IteAuxChannel(() => new HidChannel(descriptor)),
            new AcpiDriverEcReader(),
            new TongfangDeviceLeaseProvider(),
            log)
    {
    }

    internal IteAuxDriverEntry(
        Func<IReadOnlyList<HidDeviceDescriptor>> enumerate,
        Func<HidDeviceDescriptor, IteAuxChannel> channelFactory,
        IEcByteReader ec,
        IDeviceLeaseProvider leaseProvider,
        Action<string>? log = null)
    {
        _enumerate = enumerate;
        _channelFactory = channelFactory;
        _ec = ec;
        _leaseProvider = leaseProvider;
        _log = log;
    }

    public string DriverId => Id;
    public string DefaultLayoutId => DefaultLayout;
    public Func<string, bool> InterfacePathFilter => MatchesPath;
    public string? LeaseWarning { get; private set; }

    public bool TryOpen(KeyboardLayout layout, ICollection<ILightingDevice> devices, out string detail)
    {
        detail = "";
        HidDeviceDescriptor? lightbar = null;
        HidDeviceDescriptor? hinge = null;
        foreach (var d in _enumerate())
        {
            if (d.VendorId != TongfangIds.VendorId) continue;
            if (d.ProductId == TongfangIds.LightbarProductId && d.Usage == TongfangIds.LightbarUsage && lightbar == null)
                lightbar = d;
            else if (d.ProductId == TongfangIds.HingeProductId && hinge == null)
                hinge = d;
        }
        if (lightbar == null && hinge == null) return false;

        string? biosProject = IteBiosProject.Read(_ec);
        IteAuxChannel? channel = null;
        IteLightingCapability? capability = null;
        byte? rawCapability = null;
        HidDeviceDescriptor primary = lightbar ?? hinge!;
        try
        {
            channel = _channelFactory(primary);
            if (!channel.EnsureOpen())
            {
                detail = $"ITE {primary.ProductId:X4} 打开失败";
                channel.Dispose();
                return false;
            }
            if (lightbar != null && channel.TryReadCapability(out byte raw))
            {
                rawCapability = raw;
                if (IteLightingCapability.TryDecode(raw, biosProject, out var decoded)) capability = decoded;
            }

            bool mountLightbar = lightbar != null && (capability == null || capability.Value.Lightbar);
            bool hasLogo = capability?.AnyLogo == true || hinge != null;
            if (!mountLightbar && !hasLogo)
            {
                detail = capability is { } c
                    ? $"ITE 0xA2=0x{c.Raw:X2}，未检测到灯带/Logo"
                    : $"ITE 0xA2={(rawCapability is { } r ? $"0x{r:X2}" : "读取失败")}，项目码 {biosProject ?? "未知"}，未检测到灯带/Logo";
                channel.Dispose();
                return false;
            }

            if (!EnsureLease(primary, out string? leaseDetail))
            {
                LeaseWarning = leaseDetail;
                detail = leaseDetail ?? "";
                channel.Dispose();
                return false;
            }
            LeaseWarning = null;

            var parts = new List<string>();
            if (mountLightbar)
            {
                devices.Add(new IteLightbarDevice(channel, new DeviceKey(AuxKey(lightbar!, IteLightbarDevice.KeySuffix)), lightbar!.DeviceName, _log));
                parts.Add("同方 USB 灯带（ITE 7001）");
            }
            if (hasLogo)
            {
                bool lettering = capability?.LetteringLogo == true;
                HidDeviceDescriptor target = lightbar ?? hinge!;
                devices.Add(new IteUsbLogoDevice(channel, new DeviceKey(AuxKey(target, IteUsbLogoDevice.KeySuffix)), lettering, target.DeviceName, _log));
                parts.Add(lettering ? "同方 USB Logo（ITE 字母形）" : "同方 USB Logo（ITE 图标形）");
            }
            detail = string.Join("；", parts);
            if (capability is { } cap) detail += $"，ITE 0xA2=0x{cap.Raw:X2}";
            return true;
        }
        finally
        {
            // 设备各自持有通道引用；这里释放入口自身的一份。
            channel?.Dispose();
        }
    }

    private bool EnsureLease(HidDeviceDescriptor descriptor, out string? detail)
    {
        detail = null;
        string leaseKey = TongfangDeviceKeyFormat.Format(descriptor.VendorId, descriptor.ProductId, descriptor.UsagePage, descriptor.InterfaceNumber);
        if (_leases.ContainsKey(leaseKey)) return true;
        var acquired = _leaseProvider.TryAcquire(new DeviceKey(leaseKey), TimeSpan.FromMilliseconds(200));
        if (!acquired.Succeeded || acquired.Lease == null)
        {
            detail = string.IsNullOrEmpty(acquired.Detail) ? "设备租约获取失败" : acquired.Detail;
            return false;
        }
        _leases[leaseKey] = acquired.Lease;
        return true;
    }

    private static string AuxKey(HidDeviceDescriptor descriptor, string suffix) =>
        TongfangDeviceKeyFormat.Format(descriptor.VendorId, descriptor.ProductId, descriptor.UsagePage, descriptor.InterfaceNumber) + ":" + suffix;

    private static bool MatchesPath(string path) =>
        !string.IsNullOrEmpty(path)
        && path.Contains("vid_048d", StringComparison.OrdinalIgnoreCase)
        && (path.Contains("pid_7001", StringComparison.OrdinalIgnoreCase) || path.Contains("pid_7000", StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        foreach (var lease in _leases.Values)
        {
            try { lease.Dispose(); } catch { }
        }
        _leases.Clear();
    }
}
