using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TopLapRgb.Drivers.Tongfang.Hid;

namespace TopLapRgb.Diag;

internal sealed class DeviceRegistry
{
    public const string StatusVerified = "verified";
    public const string StatusExperimental = "experimental";
    public const string StatusUnlisted = "unlisted";
    public const string StatusUnconfigured = "unconfigured";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private DeviceRegistry(bool configured, string? error, IReadOnlyList<DeviceRegistration> devices)
    {
        Configured = configured;
        Error = error;
        Devices = devices;
    }

    public bool Configured { get; }
    public string? Error { get; }
    public IReadOnlyList<DeviceRegistration> Devices { get; }

    public static DeviceRegistry Load(string path)
    {
        if (!File.Exists(path))
            return new DeviceRegistry(false, null, Array.Empty<DeviceRegistration>());
        RegistryDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<RegistryDocument>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new DeviceRegistry(false, "devices.json 解析失败：" + ex.Message, Array.Empty<DeviceRegistration>());
        }

        var entries = document?.Devices;
        if (entries == null) return new DeviceRegistry(false, "devices.json 缺少 devices 数组", Array.Empty<DeviceRegistration>());
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            string? invalid = Validate(entry);
            if (invalid != null)
                return new DeviceRegistry(false, $"devices.json 第 {i + 1} 条无效：{invalid}", Array.Empty<DeviceRegistration>());
        }
        return new DeviceRegistry(true, null, entries);
    }

    public DeviceRegistration? Match(HidDeviceDescriptor descriptor, string? dmiBoard)
    {
        foreach (var entry in Devices)
        {
            if (!HexEquals(entry.Vid, descriptor.VendorId)) continue;
            if (!HexEquals(entry.Pid, descriptor.ProductId)) continue;
            if (!HexEquals(entry.UsagePage, descriptor.UsagePage)) continue;
            if (entry.InterfaceNumber != descriptor.InterfaceNumber) continue;
            if (!string.IsNullOrWhiteSpace(entry.DmiBoard)
                && !string.Equals(entry.DmiBoard.Trim(), dmiBoard?.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.DmiBoards is { Count: > 0 }
                && !entry.DmiBoards.Any(b => !string.IsNullOrWhiteSpace(b)
                    && string.Equals(b.Trim(), dmiBoard?.Trim(), StringComparison.OrdinalIgnoreCase))) continue;
            return entry;
        }
        return null;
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
        string trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[2..];
        return ushort.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort parsed) && parsed == value;
    }

    private sealed class RegistryDocument
    {
        [JsonPropertyName("version")]
        public int Version { get; set; }

        [JsonPropertyName("devices")]
        public List<DeviceRegistration>? Devices { get; set; }
    }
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

    [JsonPropertyName("profile")]
    public string Profile { get; set; } = "";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "";
}
