using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>恢复快照存储的厂商适配：新格式独立文件读写，不覆盖同方运行标记。</summary>
public sealed class TongfangRestoreMarkerStore : IRestoreMarkerStore
{
    public const string DriverId = "tongfang-ite";

    private const string FilePrefix = "restore-";

    // 与 TongfangModeMarker 共用目录重定向，测试可统一隔离存储目录。
    private static string StoreDirectory => TongfangModeMarker.DirectoryOverride
        ?? TongfangSharedDirectory.DefaultDirectory;

    public bool TryRead(string deviceKey, out DeviceRestoreSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(deviceKey)) return false;
        try
        {
            string normalizedKey = DeviceIdentityAliases.NormalizeDeviceKey(deviceKey) ?? deviceKey;
            foreach (string path in PathsFor(normalizedKey))
            {
                if (!File.Exists(path)) continue;
                StoredSnapshot? stored = JsonSerializer.Deserialize(File.ReadAllText(path), TongfangJsonContext.Default.StoredSnapshot);
                if (stored == null || string.IsNullOrWhiteSpace(stored.DeviceKey)) return false;
                string storedKey = DeviceIdentityAliases.NormalizeDeviceKey(stored.DeviceKey) ?? stored.DeviceKey;
                if (!string.Equals(storedKey, normalizedKey, StringComparison.Ordinal)) return false;
                string driverId = DeviceIdentityAliases.NormalizeDriverId(stored.DriverId ?? "") ?? "";
                snapshot = new DeviceRestoreSnapshot(storedKey, driverId, stored.PayloadJson ?? "", stored.Version);
                return true;
            }
            return false;
        }
        catch
        {
            snapshot = null;
            return false;
        }
    }

    public bool Write(DeviceRestoreSnapshot snapshot)
    {
        if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.DeviceKey)) return false;
        try
        {
            if (!TongfangSharedDirectory.TryEnsureExists(StoreDirectory, out _)) return false;
            string deviceKey = DeviceIdentityAliases.NormalizeDeviceKey(snapshot.DeviceKey) ?? snapshot.DeviceKey;
            string driverId = DeviceIdentityAliases.NormalizeDriverId(snapshot.DriverId ?? "") ?? "";
            string path = FilePath(deviceKey);
            string temp = path + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                var stored = new StoredSnapshot
                {
                    DeviceKey = deviceKey,
                    DriverId = driverId,
                    PayloadJson = snapshot.PayloadJson ?? "",
                    Version = snapshot.Version,
                };
                File.WriteAllText(temp, JsonSerializer.Serialize(stored, TongfangJsonContext.Default.StoredSnapshot));
                File.Move(temp, path, overwrite: true);
                return true;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
        catch
        {
            return false;
        }
    }

    public bool Clear(string deviceKey)
    {
        if (string.IsNullOrWhiteSpace(deviceKey)) return false;
        try
        {
            string normalizedKey = DeviceIdentityAliases.NormalizeDeviceKey(deviceKey) ?? deviceKey;
            foreach (string path in PathsFor(normalizedKey))
                if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IEnumerable<string> PathsFor(string deviceKey)
    {
        yield return FilePath(deviceKey);
        if (string.Equals(deviceKey, EcLogoDevice.KeyValue, StringComparison.Ordinal))
            yield return FilePath(TongfangIdentityAliases.LegacyEcLogoKey);
    }

    private static string FilePath(string deviceKey)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(deviceKey)))[..16];
        return Path.Combine(StoreDirectory, FilePrefix + hash + ".json");
    }

    internal sealed class StoredSnapshot
    {
        public string DeviceKey { get; init; } = "";
        public string DriverId { get; init; } = "";
        public string PayloadJson { get; init; } = "";
        public int Version { get; init; } = 1;
    }
}
