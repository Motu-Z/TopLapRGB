using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Diag;

internal sealed class DeviceRegistry
{
    public const string StatusVerified = "verified";
    public const string StatusExperimental = "experimental";
    public const string StatusUnlisted = "unlisted";
    public const string StatusUnconfigured = "unconfigured";

    private DeviceRegistry(bool configured, string? error, IReadOnlyList<DeviceRegistration> devices)
    {
        Configured = configured;
        Error = error;
        Devices = devices;
    }

    public bool Configured { get; }
    public string? Error { get; }
    public IReadOnlyList<DeviceRegistration> Devices { get; }

    /// <summary>读取 devices/ 目录下全部厂商 JSON；传入单文件时兼容旧格式。</summary>
    public static DeviceRegistry Load(string path)
    {
        if (Directory.Exists(path))
        {
            string[] files = Directory.GetFiles(path, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0) return new DeviceRegistry(false, null, Array.Empty<DeviceRegistration>());
            var merged = new List<DeviceRegistration>();
            foreach (string file in files)
            {
                DeviceRegistry part = LoadFile(file, "devices/" + Path.GetFileName(file));
                if (!part.Configured) return new DeviceRegistry(false, part.Error, Array.Empty<DeviceRegistration>());
                merged.AddRange(part.Devices);
            }
            return new DeviceRegistry(true, null, merged);
        }
        return File.Exists(path)
            ? LoadFile(path, "devices/" + Path.GetFileName(path))
            : new DeviceRegistry(false, null, Array.Empty<DeviceRegistration>());
    }

    private static DeviceRegistry LoadFile(string path, string label)
    {
        RegistryDocument? document;
        try
        {
            document = JsonSerializer.Deserialize(File.ReadAllText(path), DiagRegistryJsonContext.Default.RegistryDocument);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new DeviceRegistry(false, $"{label} 解析失败：" + ex.Message, Array.Empty<DeviceRegistration>());
        }

        var entries = document?.Devices;
        if (entries == null) return new DeviceRegistry(false, $"{label} 缺少 devices 数组", Array.Empty<DeviceRegistration>());
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            string? invalid = Validate(entry);
            if (invalid != null)
                return new DeviceRegistry(false, $"{label} 第 {i + 1} 条无效：{invalid}", Array.Empty<DeviceRegistration>());
        }
        return new DeviceRegistry(true, null, entries);
    }

    public DeviceRegistration? Match(HidDeviceDescriptor descriptor, string? dmiBoard, string? biosVersion = null)
    {
        DeviceRegistration? best = null;
        int bestScore = -1;
        foreach (var entry in Devices)
        {
            if (!HexEquals(entry.Vid, descriptor.VendorId)) continue;
            if (!HexEquals(entry.Pid, descriptor.ProductId)) continue;
            if (!HexEquals(entry.UsagePage, descriptor.UsagePage)) continue;
            if (entry.InterfaceNumber != descriptor.InterfaceNumber) continue;
            int score = DeviceLayoutMap.MatchPriority(entry.DmiBoard, entry.DmiBoards, entry.BiosPrefixes, dmiBoard, biosVersion);
            if (score < 0 || score <= bestScore) continue;
            bestScore = score;
            best = entry;
        }
        return best;
    }

    public IReadOnlyList<string> PathsOfProfilesNotFound(string repositoryRoot)
    {
        var missing = new List<string>();
        foreach (var entry in Devices)
        {
            string profile = Path.GetFileName(entry.Profile.Trim());
            string path = Path.Combine(repositoryRoot, "layouts", profile.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? profile : profile + ".json");
            if (!File.Exists(path)) missing.Add(entry.Profile);
        }
        return missing;
    }

    private static string? Validate(DeviceRegistration entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Vid)) return "缺少 vid";
        if (string.IsNullOrWhiteSpace(entry.Pid)) return "缺少 pid";
        if (string.IsNullOrWhiteSpace(entry.UsagePage)) return "缺少 usage_page";
        if (string.IsNullOrWhiteSpace(entry.Profile)) return "缺少 profile";
        if (entry.Status is not (StatusVerified or StatusExperimental))
            return $"status 必须为 {StatusVerified} 或 {StatusExperimental}";
        return null;
    }

    private static bool HexEquals(string text, ushort value)
    {
        ReadOnlySpan<char> span = text.AsSpan().Trim();
        if (span.Length > 2 && span[0] == '0' && (span[1] == 'x' || span[1] == 'X')) span = span[2..];
        return ushort.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort parsed) && parsed == value;
    }
}

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(RegistryDocument))]
[JsonSerializable(typeof(DeviceRegistration))]
internal sealed partial class DiagRegistryJsonContext : JsonSerializerContext;

internal sealed class RegistryDocument
{
    [JsonPropertyName("version")]
    public int Version { get; set; }

    [JsonPropertyName("devices")]
    public List<DeviceRegistration>? Devices { get; set; }
}

internal sealed class DeviceRegistration
{
    [JsonPropertyName("vid")]
    public string Vid { get; set; } = "";

    [JsonPropertyName("pid")]
    public string Pid { get; set; } = "";

    [JsonPropertyName("usage_page")]
    public string UsagePage { get; set; } = "";

    [JsonPropertyName("interface_number")]
    public int InterfaceNumber { get; set; }

    [JsonPropertyName("protocol")]
    public string? Protocol { get; set; }

    [JsonPropertyName("dmi_board")]
    public string? DmiBoard { get; set; }

    [JsonPropertyName("dmi_boards")]
    public List<string>? DmiBoards { get; set; }

    [JsonPropertyName("bios_prefixes")]
    public List<string>? BiosPrefixes { get; set; }

    [JsonPropertyName("profile")]
    public string Profile { get; set; } = "";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "";
}
