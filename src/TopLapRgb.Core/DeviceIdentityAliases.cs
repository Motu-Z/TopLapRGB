using System.Collections.Concurrent;

namespace TopLapRgb.Core;

/// <summary>旧设备标识到当前标识的兼容别名表；由驱动注册，状态与配置读取时统一规范化。</summary>
public static class DeviceIdentityAliases
{
    private static readonly ConcurrentDictionary<string, string> DeviceKeys = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string> DriverIds = new(StringComparer.Ordinal);

    public static void RegisterDeviceKey(string legacy, string current)
    {
        if (string.IsNullOrWhiteSpace(legacy) || string.IsNullOrWhiteSpace(current)) return;
        if (string.Equals(legacy, current, StringComparison.Ordinal)) return;
        DeviceKeys[legacy] = current;
    }

    public static void RegisterDriverId(string legacy, string current)
    {
        if (string.IsNullOrWhiteSpace(legacy) || string.IsNullOrWhiteSpace(current)) return;
        if (string.Equals(legacy, current, StringComparison.Ordinal)) return;
        DriverIds[legacy] = current;
    }

    public static string? NormalizeDeviceKey(string? key) =>
        key != null && DeviceKeys.TryGetValue(key, out string? current) ? current : key;

    public static string? NormalizeDriverId(string? driverId) =>
        driverId != null && DriverIds.TryGetValue(driverId, out string? current) ? current : driverId;

    public static bool TryMapDeviceKey(string? key, out string current)
    {
        if (key != null && DeviceKeys.TryGetValue(key, out string? mapped))
        {
            current = mapped;
            return true;
        }
        current = key ?? "";
        return false;
    }

    public static bool TryMapDriverId(string? driverId, out string current)
    {
        if (driverId != null && DriverIds.TryGetValue(driverId, out string? mapped))
        {
            current = mapped;
            return true;
        }
        current = driverId ?? "";
        return false;
    }
}
