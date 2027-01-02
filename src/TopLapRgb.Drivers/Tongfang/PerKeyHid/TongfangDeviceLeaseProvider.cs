using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>同方键盘租约的厂商适配：仅接受同方逐键键盘规范键。</summary>
public sealed class TongfangDeviceLeaseProvider : IDeviceLeaseProvider
{
    private const string DefaultLeasePrefix = "TopLapRgb.Device";

    private readonly string _leasePrefix;

    public TongfangDeviceLeaseProvider() : this(DefaultLeasePrefix) { }

    internal TongfangDeviceLeaseProvider(string leasePrefix)
    {
        if (string.IsNullOrWhiteSpace(leasePrefix)) throw new ArgumentException("leasePrefix 不能为空", nameof(leasePrefix));
        _leasePrefix = leasePrefix;
    }

    public DeviceLeaseAcquireResult TryAcquire(DeviceKey key, TimeSpan wait)
    {
        if (!TryMapToLeaseName(key, out string? leaseName))
            return new DeviceLeaseAcquireResult(false, null,
                $"不支持的设备键：{key.Value}（仅支持同方逐键键盘、ITE 其他灯光、EC Logo、EC 直控灯带或 EC 单区键盘规范键）");
        if (!TongfangDeviceLease.TryAcquire(leaseName!, wait, out var inner, out string message) || inner == null)
            return new DeviceLeaseAcquireResult(false, null, string.IsNullOrEmpty(message) ? "设备租约获取失败" : message);
        return new DeviceLeaseAcquireResult(true, new TongfangLease(key, inner), "");
    }

    private bool TryMapToLeaseName(DeviceKey key, out string? leaseName)
    {
        leaseName = null;
        string rawValue = key.Value;
        if (string.Equals(rawValue, EcLogoDevice.KeyValue, StringComparison.Ordinal))
        {
            leaseName = _leasePrefix + "." + LeaseHash(rawValue);
            return true;
        }
        if (string.Equals(rawValue, EcLightbarDevice.KeyValue, StringComparison.Ordinal)
            || string.Equals(rawValue, EcSingleZoneKeyboardDevice.KeyValue, StringComparison.Ordinal))
        {
            leaseName = _leasePrefix + "." + LeaseHash(rawValue);
            return true;
        }
        string value = rawValue;
        int functionIndex = value.LastIndexOf(':');
        if (functionIndex > 0)
        {
            string function = value[(functionIndex + 1)..];
            if (function is "lightbar" or "logo" or "hinge") value = value[..functionIndex];
        }
        if (!HidDeviceKeyFormat.TryParse(value, out ushort vendorId, out ushort productId, out ushort usagePage, out int interfaceNumber))
            return false;
        if (vendorId != TongfangIds.VendorId) return false;
        if (productId is TongfangIds.LightbarProductId or TongfangIds.HingeProductId)
        {
            leaseName = _leasePrefix + "." + LeaseHash(rawValue);
            return true;
        }
        if (!HidKeyboardScoring.IsPerKeyKeyboard(productId)) return false;
        if (usagePage != TongfangIds.PerKeyUsagePage) return false;
        // 租约名按规范 DeviceKey 哈希派生，不同设备互不阻塞，不再共用厂商级单实例名。
        leaseName = _leasePrefix + "." + LeaseHash(rawValue);
        return true;
    }

    private static string LeaseHash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();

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
