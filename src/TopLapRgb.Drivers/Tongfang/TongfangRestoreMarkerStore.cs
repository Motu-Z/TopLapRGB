using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>恢复快照存储的厂商兼容适配：可读旧同方标记，新格式独立文件写入，不覆盖旧标记。</summary>
public sealed class TongfangRestoreMarkerStore : IRestoreMarkerStore
{
    public const string DriverId = "tongfang-ite";

    private const string FilePrefix = "restore-";

    // 与 TongfangModeMarker 共用目录重定向，测试可同时隔离旧标记与新格式文件。
    private static string StoreDirectory => TongfangModeMarker.DirectoryOverride
        ?? TongfangSharedDirectory.DefaultDirectory;

    public bool TryRead(string deviceKey, out DeviceRestoreSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(deviceKey)) return false;
        try
        {
            MarkerSnapshot? legacy = TongfangModeMarker.ReadSnapshot();
            if (legacy != null)
            {
                string legacyKey = TongfangDeviceKeyFormat.Format(legacy.VendorId, legacy.ProductId, legacy.UsagePage, legacy.InterfaceNumber);
                if (string.Equals(legacyKey, deviceKey, StringComparison.Ordinal))
                {
                    snapshot = FromLegacy(legacy);
                    return snapshot != null;
                }
            }
            string path = FilePath(deviceKey);
            if (!File.Exists(path)) return false;
            StoredSnapshot? stored = JsonSerializer.Deserialize(File.ReadAllText(path), TongfangJsonContext.Default.StoredSnapshot);
            if (stored == null || string.IsNullOrWhiteSpace(stored.DeviceKey)) return false;
            if (!string.Equals(stored.DeviceKey, deviceKey, StringComparison.Ordinal)) return false;
            snapshot = new DeviceRestoreSnapshot(stored.DeviceKey, stored.DriverId ?? "", stored.PayloadJson ?? "", stored.Version);
            return true;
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
            string path = FilePath(snapshot.DeviceKey);
            string temp = path + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                var stored = new StoredSnapshot
                {
                    DeviceKey = snapshot.DeviceKey,
                    DriverId = snapshot.DriverId ?? "",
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
            string path = FilePath(deviceKey);
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static DeviceRestoreSnapshot? FromLegacy(MarkerSnapshot marker)
    {
        try
        {
            var payload = new LegacyPayload
            {
                VendorId = marker.VendorId,
                ProductId = marker.ProductId,
                UsagePage = marker.UsagePage,
                Usage = marker.Usage,
                InterfaceNumber = marker.InterfaceNumber,
                FirmwareVersion = marker.FirmwareVersion,
                Dirty = marker.Dirty,
                DevicePath = marker.DevicePath,
                LightingValid = marker.LightingValid,
                ModeKind = marker.ModeKind,
                EffectCode = marker.EffectCode,
                Speed = marker.Speed,
                Brightness = marker.Brightness,
                DirectionByte = marker.DirectionByte,
                RawSpeedByte = marker.RawSpeedByte,
                RawBrightnessByte = marker.RawBrightnessByte,
            };
            string key = TongfangDeviceKeyFormat.Format(marker.VendorId, marker.ProductId, marker.UsagePage, marker.InterfaceNumber);
            return new DeviceRestoreSnapshot(key, DriverId, JsonSerializer.Serialize(payload, TongfangJsonContext.Default.LegacyPayload), marker.Version);
        }
        catch
        {
            return null;
        }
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

    internal sealed class LegacyPayload
    {
        public ushort VendorId { get; init; }
        public ushort ProductId { get; init; }
        public ushort UsagePage { get; init; }
        public ushort Usage { get; init; }
        public int InterfaceNumber { get; init; }
        public byte FirmwareVersion { get; init; }
        public bool Dirty { get; init; }
        public string DevicePath { get; init; } = "";
        public bool LightingValid { get; init; }
        public int ModeKind { get; init; }
        public int EffectCode { get; init; }
        public int Speed { get; init; }
        public int Brightness { get; init; }
        public int DirectionByte { get; init; }
        public int RawSpeedByte { get; init; }
        public int RawBrightnessByte { get; init; }
    }
}
