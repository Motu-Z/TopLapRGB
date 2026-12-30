using System.Globalization;
using System.Text.Json;

namespace TopLapRgb.Core;

public readonly record struct LayoutTemplateKey(string Id, string Label, float X, float Y, float W, float H, int Zone);

/// <summary>u 单位基础模板：坐标以标准键距 1u 为单位，加载时按包围盒归一化。</summary>
public sealed class LayoutTemplate
{
    public const string FormatName = "toplaprgb.layout-template";
    public const int CurrentVersion = 1;
    public const float DefaultGap = 0.005f;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Category { get; init; }
    public required float Gap { get; init; }
    public required ZoneInfo[] Zones { get; init; }
    public required LayoutTemplateKey[] Keys { get; init; }

    public static LayoutTemplate FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("布局模板 JSON 为空。");
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("布局模板 JSON 语法错误：" + ex.Message, ex);
        }
        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("布局模板 JSON 顶层必须是对象。");
            string? format = LayoutDefinition.ReadString(root, "format");
            if (!string.Equals(format, FormatName, StringComparison.Ordinal))
                throw new InvalidDataException($"不支持的布局模板格式：{format ?? "(缺失)"}（期望 {FormatName}）。");
            int version = LayoutDefinition.ReadInt(root, "version") ?? 0;
            if (version != CurrentVersion)
                throw new InvalidDataException($"不支持的布局模板版本：{version}（当前支持 {CurrentVersion}）。");

            string id = LayoutDefinition.RequireString(root, "id", "布局模板");
            string name = LayoutDefinition.ReadString(root, "name") ?? id;
            string category = LayoutDefinition.ReadString(root, "category") ?? "keyboard";
            float gap = DefaultGap;
            if (LayoutDefinition.TryGet(root, "gap", out JsonElement gapElement))
            {
                if (gapElement.ValueKind != JsonValueKind.Number || !gapElement.TryGetSingle(out gap) || gap <= 0 || gap >= 0.5f)
                    throw new InvalidDataException($"模板 {id} 的 gap 必须是 (0, 0.5) 之间的数值。");
            }
            ZoneInfo[] zones = LayoutDefinition.ParseTemplateZones(root, id);
            if (!LayoutDefinition.TryGet(root, "keys", out JsonElement keysElement) || keysElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"模板 {id} 缺少 keys 数组。");
            int count = keysElement.GetArrayLength();
            if (count == 0) throw new InvalidDataException($"模板 {id} 缺少非空的 keys 按键列表。");
            var keys = new List<LayoutTemplateKey>(count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int position = 0;
            foreach (JsonElement item in keysElement.EnumerateArray())
            {
                position++;
                if (item.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"模板 {id} 第 {position} 个按键必须是对象。");
                string keyId = LayoutDefinition.RequireString(item, "id", $"模板 {id} 第 {position} 个按键");
                if (!seen.Add(keyId))
                    throw new InvalidDataException($"模板 {id} 的按键 id 重复：{keyId}");
                float x = LayoutDefinition.RequireFloat(item, "x", $"模板 {id} 按键 {keyId}");
                float y = LayoutDefinition.RequireFloat(item, "y", $"模板 {id} 按键 {keyId}");
                float w = LayoutDefinition.RequireFloat(item, "w", $"模板 {id} 按键 {keyId}");
                float h = LayoutDefinition.RequireFloat(item, "h", $"模板 {id} 按键 {keyId}");
                if (w <= 0 || h <= 0)
                    throw new InvalidDataException($"模板 {id} 按键 {keyId} 的宽高必须为正数。");
                string label = LayoutDefinition.ReadString(item, "label") ?? keyId;
                int zone = LayoutDefinition.ReadInt(item, "zone") ?? -1;
                if (zone >= zones.Length || zone < -1)
                    throw new InvalidDataException($"模板 {id} 按键 {keyId} 的 zone 无效：{zone}");
                keys.Add(new LayoutTemplateKey(keyId, label, x, y, w, h, zone));
            }
            return new LayoutTemplate
            {
                Id = id,
                Name = name,
                Category = category,
                Gap = gap,
                Zones = zones,
                Keys = keys.ToArray(),
            };
        }
    }
}

/// <summary>布局定义解析辅助：模板文件与设备布局共用的字段读取。</summary>
internal static class LayoutDefinition
{
    public const string FormatName = "toplaprgb.layout";
    public const int CurrentVersion = 2;

    public static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in obj.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    public static string? ReadString(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out JsonElement value) || value.ValueKind != JsonValueKind.String) return null;
        string? text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    public static int? ReadInt(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out JsonElement value) || value.ValueKind != JsonValueKind.Number) return null;
        return value.TryGetInt32(out int parsed) ? parsed : null;
    }

    public static float? ReadFloat(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out JsonElement value) || value.ValueKind != JsonValueKind.Number) return null;
        return value.TryGetSingle(out float parsed) ? parsed : null;
    }

    public static string RequireString(JsonElement obj, string name, string owner)
    {
        string? value = ReadString(obj, name);
        if (value == null) throw new InvalidDataException($"{owner} 缺少 {name} 字段。");
        return value;
    }

    public static float RequireFloat(JsonElement obj, string name, string owner)
    {
        if (!TryGet(obj, name, out JsonElement value) || value.ValueKind != JsonValueKind.Number || !value.TryGetSingle(out float parsed))
            throw new InvalidDataException($"{owner} 缺少数值字段 {name}。");
        return parsed;
    }

    public static void ValidateFormatVersion(JsonElement root, string? owner)
    {
        string? format = ReadString(root, "format");
        if (format == null || !string.Equals(format, FormatName, StringComparison.Ordinal))
            throw new InvalidDataException($"不支持的布局格式：{format ?? "(缺失)"}（期望 {FormatName}）。");
        int version = ReadInt(root, "version") ?? 0;
        if (version != CurrentVersion)
            throw new InvalidDataException($"不支持的布局定义版本：{version}（当前支持 {CurrentVersion}）。");
        _ = owner;
    }

    public static ZoneInfo[] ParseTemplateZones(JsonElement root, string templateId)
    {
        if (!TryGet(root, "zones", out JsonElement zonesElement) || zonesElement.ValueKind != JsonValueKind.Array || zonesElement.GetArrayLength() == 0)
        {
            return
            [
                new ZoneInfo(0, "分区 1"), new ZoneInfo(1, "分区 2"),
                new ZoneInfo(2, "分区 3"), new ZoneInfo(3, "分区 4"),
            ];
        }
        int count = Math.Min(zonesElement.GetArrayLength(), 16);
        var zones = new ZoneInfo[count];
        int index = 0;
        foreach (JsonElement item in zonesElement.EnumerateArray())
        {
            if (index >= count) break;
            string? name = item.ValueKind == JsonValueKind.Object ? ReadString(item, "name") : null;
            zones[index] = new ZoneInfo(index, string.IsNullOrEmpty(name) ? $"分区 {index + 1}" : name);
            index++;
        }
        return zones;
    }
}
