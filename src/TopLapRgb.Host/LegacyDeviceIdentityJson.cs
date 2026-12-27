using System.Text.Json;
using System.Text.Json.Nodes;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>状态与配置读写时的旧设备标识迁移：对象键名、字符串值与 driverId，冲突时新标识优先。</summary>
internal static class LegacyDeviceIdentityJson
{
    public static string MigrateText(string json, Action<string>? log = null)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException) { return json; }
        if (node == null || !MigrateNode(node)) return json;
        log?.Invoke("已迁移旧设备标识");
        return node.ToJsonString();
    }

    public static bool MigrateNode(JsonNode? node) => node switch
    {
        JsonObject obj => MigrateObject(obj),
        JsonArray array => MigrateArray(array),
        _ => false,
    };

    public static bool MigrateDocument(LightingStateDocument document)
    {
        bool changed = false;
        if (document.Global.PrimaryDeviceKey is { } primary)
        {
            string mapped = DeviceIdentityAliases.NormalizeDeviceKey(primary) ?? primary;
            if (!string.Equals(mapped, primary, StringComparison.Ordinal))
            {
                document.Global.PrimaryDeviceKey = mapped;
                changed = true;
            }
        }
        if (document.Devices.Count == 0) return changed;
        foreach (var (key, state) in document.Devices.ToList())
        {
            string mapped = DeviceIdentityAliases.NormalizeDeviceKey(key) ?? key;
            if (string.Equals(mapped, key, StringComparison.Ordinal)) continue;
            bool targetExists = document.Devices.ContainsKey(mapped);
            document.Devices.Remove(key);
            if (!targetExists && state != null) document.Devices[mapped] = state;
            changed = true;
        }
        return changed;
    }

    private static bool MigrateObject(JsonObject obj)
    {
        bool changed = false;
        foreach (var (name, value) in obj.ToList())
        {
            string mappedName = DeviceIdentityAliases.NormalizeDeviceKey(name) ?? name;
            if (!string.Equals(mappedName, name, StringComparison.Ordinal))
            {
                bool targetExists = obj.ContainsKey(mappedName);
                obj.Remove(name);
                changed = true;
                if (targetExists) continue;
                obj[mappedName] = value;
            }
            if (value is JsonValue scalar && scalar.TryGetValue<string>(out string? text))
            {
                string mappedText = DeviceIdentityAliases.NormalizeDeviceKey(text) ?? text;
                if (!string.Equals(mappedText, text, StringComparison.Ordinal))
                {
                    obj[mappedName] = mappedText;
                    changed = true;
                    continue;
                }
                if (string.Equals(mappedName, "driverId", StringComparison.OrdinalIgnoreCase))
                {
                    string mappedDriver = DeviceIdentityAliases.NormalizeDriverId(text) ?? text;
                    if (!string.Equals(mappedDriver, text, StringComparison.Ordinal))
                    {
                        obj[mappedName] = mappedDriver;
                        changed = true;
                    }
                }
            }
            else if (value != null)
            {
                changed |= MigrateNode(value);
            }
        }
        return changed;
    }

    private static bool MigrateArray(JsonArray array)
    {
        bool changed = false;
        for (int i = 0; i < array.Count; i++)
        {
            JsonNode? item = array[i];
            if (item is JsonValue scalar && scalar.TryGetValue<string>(out string? text))
            {
                string mapped = DeviceIdentityAliases.NormalizeDeviceKey(text) ?? text;
                if (!string.Equals(mapped, text, StringComparison.Ordinal))
                {
                    array[i] = mapped;
                    changed = true;
                }
            }
            else if (item != null)
            {
                changed |= MigrateNode(item);
            }
        }
        return changed;
    }
}
