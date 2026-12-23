using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TopLapRgb.Core;

/// <summary>按设备键隔离的本地键位覆盖文件（%LOCALAPPDATA%\TopLapRgb\key-overrides\*.json）。</summary>
public sealed class KeyOverrideStore
{
    public const int CurrentVersion = 1;
    private const int MaxSegmentLength = 48;

    public static KeyOverrideStore Default { get; } = new();

    public KeyOverrideStore(string? rootDirectory = null)
    {
        RootDirectory = string.IsNullOrWhiteSpace(rootDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TopLapRgb",
                "key-overrides")
            : rootDirectory;
    }

    public string RootDirectory { get; }

    public string GetPath(DeviceKey key) => Path.Combine(RootDirectory, BuildFileName(key.Value));

    public string GetPath(string deviceKey) => Path.Combine(RootDirectory, BuildFileName(deviceKey));

    public IReadOnlyDictionary<string, int> Load(DeviceKey key) => LoadFile(GetPath(key));

    public IReadOnlyDictionary<string, int> LoadFile(string path)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path)) return result;
            string json = File.ReadAllText(path, Encoding.UTF8);
            var doc = JsonSerializer.Deserialize(json, KeyOverrideJsonContext.Default.KeyOverrideDocument);
            if (doc?.Overrides == null) return result;
            foreach (var (rawId, offset) in doc.Overrides)
            {
                string id = rawId?.Trim() ?? string.Empty;
                if (id.Length == 0 || offset < 0) continue;
                result[id] = offset;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return result;
        }
        return result;
    }

    public void Save(DeviceKey key, IReadOnlyDictionary<string, int>? overrides)
    {
        string path = GetPath(key);
        var clean = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (overrides != null)
        {
            foreach (var (rawId, offset) in overrides)
            {
                string id = rawId?.Trim() ?? string.Empty;
                if (id.Length == 0 || offset < 0) continue;
                clean[id] = offset;
            }
        }
        if (clean.Count == 0)
        {
            Clear(key);
            return;
        }
        Directory.CreateDirectory(RootDirectory);
        var doc = new KeyOverrideDocument
        {
            Version = CurrentVersion,
            DeviceKey = key.Value,
            Overrides = clean,
        };
        string json = JsonSerializer.Serialize(doc, KeyOverrideJsonContext.Default.KeyOverrideDocument);
        string temp = path + ".tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    public bool Clear(DeviceKey key)
    {
        try
        {
            string path = GetPath(key);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string BuildFileName(string deviceKey)
    {
        string raw = (deviceKey ?? string.Empty).Trim();
        var sb = new StringBuilder(Math.Min(raw.Length, MaxSegmentLength));
        bool lastUnderscore = false;
        foreach (char ch in raw)
        {
            if (char.IsLetterOrDigit(ch) || ch == '-')
            {
                sb.Append(ch);
                lastUnderscore = false;
            }
            else if (!lastUnderscore)
            {
                sb.Append('_');
                lastUnderscore = true;
            }
            if (sb.Length >= MaxSegmentLength) break;
        }
        string segment = sb.ToString().Trim('_');
        if (segment.Length == 0) segment = "device";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        string suffix = Convert.ToHexString(hash)[..8].ToLowerInvariant();
        return $"{segment}-{suffix}.json";
    }
}

internal sealed class KeyOverrideDocument
{
    public int Version { get; set; } = KeyOverrideStore.CurrentVersion;
    public string DeviceKey { get; set; } = "";
    public Dictionary<string, int> Overrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true)]
[JsonSerializable(typeof(KeyOverrideDocument))]
internal sealed partial class KeyOverrideJsonContext : JsonSerializerContext;
