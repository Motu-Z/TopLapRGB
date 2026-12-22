using System.Globalization;
using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>同方键盘租约的厂商兼容适配：仅接受 legacy 名或同方逐键键盘规范键。</summary>
public sealed class TongfangDeviceLeaseProvider : IDeviceLeaseProvider
{
    // 同方默认租约键（OS 跨进程标识），保留 TopLapRgb.* 命名，勿删；统一设备键时再改名。
    public const string LegacyLeaseName = "TopLapRgb.Tongfang.Keyboard";

    private readonly string _leaseName;

    public TongfangDeviceLeaseProvider() : this(LegacyLeaseName) { }

    internal TongfangDeviceLeaseProvider(string leaseName)
    {
        if (string.IsNullOrWhiteSpace(leaseName)) throw new ArgumentException("leaseName 不能为空", nameof(leaseName));
        _leaseName = leaseName;
    }

    public DeviceLeaseAcquireResult TryAcquire(DeviceKey key, TimeSpan wait)
    {
        if (!TryMapToLeaseName(key, out string? leaseName))
            return new DeviceLeaseAcquireResult(false, null,
                $"不支持的设备键：{key.Value}（仅支持 {LegacyLeaseName} 或同方逐键键盘规范键 hid:048D:<PID>:FF03:<Interface>）");
        if (!TongfangDeviceLease.TryAcquire(leaseName!, wait, out var inner, out string message) || inner == null)
            return new DeviceLeaseAcquireResult(false, null, string.IsNullOrEmpty(message) ? "设备租约获取失败" : message);
        return new DeviceLeaseAcquireResult(true, new TongfangLease(key, inner), "");
    }

    private bool TryMapToLeaseName(DeviceKey key, out string? leaseName)
    {
        leaseName = null;
        if (string.Equals(key.Value, LegacyLeaseName, StringComparison.Ordinal))
        {
            leaseName = _leaseName;
            return true;
        }
        if (!TongfangDeviceKeyFormat.TryParse(key.Value, out ushort vendorId, out ushort productId, out ushort usagePage, out int interfaceNumber))
            return false;
        if (vendorId != TongfangIds.VendorId) return false;
        if (!HidKeyboardScoring.IsPerKeyKeyboard(productId)) return false;
        if (usagePage != TongfangIds.PerKeyUsagePage) return false;
        leaseName = _leaseName;
        return true;
    }

    private sealed class TongfangLease : IDeviceLease
    {
        private TongfangDeviceLease? _inner;

        public TongfangLease(DeviceKey key, TongfangDeviceLease inner)
        {
            Key = key;
            _inner = inner;
        }

        public DeviceKey Key { get; }

        public bool IsHeld => Volatile.Read(ref _inner) != null;

        public void Dispose() => Interlocked.Exchange(ref _inner, null)?.Dispose();
    }
}

internal static class TongfangDeviceKeyFormat
{
    public static string Format(ushort vendorId, ushort productId, ushort usagePage, int interfaceNumber) =>
        $"hid:{vendorId:X4}:{productId:X4}:{usagePage:X4}:{interfaceNumber}";

    public static bool TryParse(string? value, out ushort vendorId, out ushort productId, out ushort usagePage, out int interfaceNumber)
    {
        vendorId = 0;
        productId = 0;
        usagePage = 0;
        interfaceNumber = -1;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string[] parts = value.Split(':');
        if (parts.Length != 5 || !string.Equals(parts[0], "hid", StringComparison.OrdinalIgnoreCase)) return false;
        if (!ushort.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vendorId)) return false;
        if (!ushort.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out productId)) return false;
        if (!ushort.TryParse(parts[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out usagePage)) return false;
        if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out interfaceNumber) || interfaceNumber < 0) return false;
        return string.Equals(Format(vendorId, productId, usagePage, interfaceNumber), value, StringComparison.Ordinal);
    }
}
