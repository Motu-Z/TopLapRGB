using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>同方旧设备键与 driverId 的历史别名；状态与配置读取前调用幂等注册。</summary>
public static class TongfangIdentityAliases
{
    public const string LegacyEcLogoKey = "ec:tongfang:mro57:logo";
    public const string LegacyKeyboardDriverId = "tongfang";

    public static void Register()
    {
        DeviceIdentityAliases.RegisterDeviceKey(LegacyEcLogoKey, EcLogoDevice.KeyValue);
        DeviceIdentityAliases.RegisterDriverId(LegacyKeyboardDriverId, TongfangLightingDevice.Id);
    }
}
