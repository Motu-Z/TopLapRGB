using System.Text.Json;
using System.Text.Json.Serialization;

namespace TopLapRgb.Core;

public readonly record struct ZoneInfo(int Id, string Name);

public readonly record struct LedPoint(
    int Index, string Id, string Label, float X, float Y, float Width, float Height, int Zone,
    int Row = 0, int Col = 0, int Rows = 0, int RowStart = 0, int RowLen = 0);

public sealed class KeyboardLayout
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required float Width { get; init; }
    public required float Height { get; init; }
    public required ZoneInfo[] Zones { get; init; }
    public required LedPoint[] Leds { get; init; }
    public IReadOnlyDictionary<string, int> SlotOverrides { get; init; } = EmptySlotOverrides;
    public IReadOnlyDictionary<int, int[]> Mirrors { get; init; } = EmptyMirrors;
    public IReadOnlyList<string> Unlit { get; init; } = Array.Empty<string>();

    private static readonly Dictionary<string, int> EmptySlotOverrides = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, int[]> EmptyMirrors = new();

    /// <summary>物理宽高比（宽/高），用于等比例距离计算。</summary>
    public float AspectRatio => Width > 0f && Height > 0f ? Width / Height : 1f;

    public static KeyboardLayout FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("布局 JSON 为空。");
        using (JsonDocument probe = ParseDocument(json))
        {
            ValidateShape(probe.RootElement);
        }
        LayoutDto? dto = JsonSerializer.Deserialize(json, KeyboardLayoutJsonContext.Default.LayoutDto);
        if (dto == null) throw new InvalidDataException("布局 JSON 内容为空。");
        if (string.IsNullOrWhiteSpace(dto.Id)) throw new InvalidDataException("布局 JSON 缺少 id 字段。");
        if (string.IsNullOrWhiteSpace(dto.Name)) throw new InvalidDataException("布局 JSON 缺少 name 字段。");
        var zones = BuildZones(dto.Zones);
        KeyboardLayout layout;
        if (dto.Leds is { Length: > 0 })
        {
            layout = FromNormalized(dto, zones);
        }
        else
        {
            if (dto.Rows == null || dto.Rows.Length == 0) throw new InvalidDataException("布局 JSON 缺少非空的 leds 或 rows 按键列表。");
            if (dto.UnitsW <= 0 || dto.UnitsH <= 0) throw new InvalidDataException("布局 JSON 的 unitsW / unitsH 必须为正数。");
            layout = FromRows(dto, zones);
        }
        ValidateLeds(layout.Leds);
        return layout;
    }

    public static KeyboardLayout LoadFile(string path) => FromJson(File.ReadAllText(path));

    /// <summary>为按灯寻址的辅灯设备生成单行线性布局，每灯一个 Zone。</summary>
    public static KeyboardLayout CreateLinearZones(string id, string name, int count)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        var zones = new ZoneInfo[count];
        var leds = new LedPoint[count];
        for (int i = 0; i < count; i++)
        {
            zones[i] = new ZoneInfo(i, $"Z{i}");
            leds[i] = new LedPoint(i, $"L{i}", $"L{i + 1}", (i + 0.5f) / count, 0.5f, 1f / count, 1f,
                i, 0, i, 1, 0, count);
        }
        return new KeyboardLayout
        {
            Id = id,
            Name = name,
            Width = count,
            Height = 1,
            Zones = zones,
            Leds = leds,
        };
    }

    private static JsonDocument ParseDocument(string json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("布局 JSON 语法错误：" + ex.Message, ex);
        }
    }

    private static void ValidateShape(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("布局 JSON 顶层必须是对象。");
        bool hasLeds = HasNonEmptyArray(root, "leds");
        bool hasRows = HasNonEmptyArray(root, "rows");
        if (hasLeds || hasRows) return;
        bool patchLike = HasProperty(root, "slot_overrides") || HasProperty(root, "mirrors")
            || HasProperty(root, "unlit_keys") || HasProperty(root, "unmapped_slots")
            || HasProperty(root, "layout_id") || HasProperty(root, "layout_name");
        throw new InvalidDataException(patchLike
            ? "检测到 slot_overrides 补丁 JSON，不是完整布局 JSON；请导入包含 leds/rows 的完整布局，或把补丁字段合并到布局文件后再导入。"
            : "布局 JSON 缺少非空的 leds 或 rows 按键列表。");
    }

    private static bool HasProperty(JsonElement obj, string name)
    {
        foreach (var prop in obj.EnumerateObject())
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool HasNonEmptyArray(JsonElement obj, string name)
    {
        foreach (var prop in obj.EnumerateObject())
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase)
                && prop.Value.ValueKind == JsonValueKind.Array
                && prop.Value.GetArrayLength() > 0)
                return true;
        return false;
    }

    private static void ValidateLeds(LedPoint[] leds)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indexes = new HashSet<int>();
        foreach (var led in leds)
        {
            if (!indexes.Add(led.Index)) throw new InvalidDataException($"布局按键 index 重复：{led.Index}");
            if (!ids.Add(led.Id)) throw new InvalidDataException($"布局按键 id 重复：{led.Id}");
            if (led.Width <= 0 || led.Height <= 0) throw new InvalidDataException($"布局按键 {led.Id} 的宽高必须为正数。");
        }
    }

    private static KeyboardLayout FromRows(LayoutDto dto, ZoneInfo[] zones)
    {
        int zoneCount = zones.Length;
        int rowCount = dto.Rows!.Length;
        var leds = new List<LedPoint>();
        foreach (var row in dto.Rows)
        {
            if (row.Keys == null) continue;
            int rowIdx = leds.Count == 0 ? 0 : leds[^1].Row + 1;
            int rowStart = leds.Count;
            int rowLen = row.Keys.Length;
            for (int k = 0; k < rowLen; k++)
            {
                var key = row.Keys[k];
                float w = key.W <= 0 ? 1f : key.W;
                float x = (key.X + w * 0.5f) / dto.UnitsW;
                float y = (row.Y + 0.5f) / dto.UnitsH;
                int zone = key.Zone >= 0 ? key.Zone : Math.Clamp((int)(x * zoneCount), 0, zoneCount - 1);
                int index = leds.Count;
                string id = string.IsNullOrWhiteSpace(key.Id) ? $"k{index:D3}" : key.Id.Trim();
                leds.Add(new LedPoint(index, id, string.IsNullOrEmpty(key.Label) ? $"K{index}" : key.Label,
                    x, y, w / dto.UnitsW, 1f / dto.UnitsH, zone, rowIdx, k, rowCount, rowStart, rowLen));
            }
        }
        if (leds.Count == 0) throw new InvalidDataException("布局 JSON 缺少有效按键。");
        var profile = BuildProfile(dto);
        return new KeyboardLayout
        {
            Id = dto.Id.Trim(),
            Name = dto.Name.Trim(),
            Width = dto.UnitsW,
            Height = dto.UnitsH,
            Zones = zones,
            Leds = leds.ToArray(),
            SlotOverrides = profile.Overrides,
            Mirrors = profile.Mirrors,
            Unlit = profile.Unlit,
        };
    }

    private static KeyboardLayout FromNormalized(LayoutDto dto, ZoneInfo[] zones)
    {
        if (dto.Width <= 0 || dto.Height <= 0) throw new InvalidDataException("布局 JSON 的 width / height 必须为正数。");
        var profile = BuildProfile(dto);
        var source = dto.Leds!;
        int count = source.Length;
        int zoneCount = zones.Length;

        var rowOf = new int[count];
        int row = -1;
        float rowTopY = 0;
        for (int i = 0; i < count; i++)
        {
            var key = source[i];
            float topY = RowAnchorY(dto, key);
            if (key.Row >= 0)
            {
                if (key.Row > row)
                {
                    row = key.Row;
                    rowTopY = topY;
                }
            }
            else if (row < 0 || MathF.Abs(topY - rowTopY) > 0.01f)
            {
                row++;
                rowTopY = topY;
            }
            rowOf[i] = row;
        }

        int totalRows = row + 1;
        var rowStart = new int[totalRows];
        Array.Fill(rowStart, -1);
        var rowLen = new int[totalRows];
        var colOf = new int[count];
        for (int i = 0; i < count; i++)
        {
            int r = rowOf[i];
            if (rowStart[r] < 0) rowStart[r] = i;
            colOf[i] = rowLen[r]++;
        }

        var leds = new LedPoint[count];
        for (int i = 0; i < count; i++)
        {
            var key = source[i];
            float x = Math.Clamp(CoordX(dto, key), 0f, 1f);
            float y = Math.Clamp(CoordY(dto, key), 0f, 1f);
            float w = CoordW(dto, key);
            float h = CoordH(dto, key);
            int r = rowOf[i];
            int zone = key.Zone >= 0
                ? Math.Clamp(key.Zone, 0, zoneCount - 1)
                : Math.Clamp((int)(x * zoneCount), 0, zoneCount - 1);
            string id = string.IsNullOrWhiteSpace(key.Id) ? $"k{i:D3}" : key.Id.Trim();
            leds[i] = new LedPoint(i, id, string.IsNullOrWhiteSpace(key.Label) ? $"K{i}" : key.Label,
                x, y, w, h, zone, r, colOf[i], totalRows, rowStart[r], rowLen[r]);
        }

        return new KeyboardLayout
        {
            Id = dto.Id.Trim(),
            Name = dto.Name.Trim(),
            Width = dto.Width,
            Height = dto.Height,
            Zones = zones,
            Leds = leds,
            SlotOverrides = profile.Overrides,
            Mirrors = profile.Mirrors,
            Unlit = profile.Unlit,
        };
    }

    private static (Dictionary<string, int> Overrides, Dictionary<int, int[]> Mirrors, string[] Unlit) BuildProfile(LayoutDto dto)
    {
        var overrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (dto.SlotOverrides != null)
        {
            foreach (var (key, value) in dto.SlotOverrides)
            {
                string id = key?.Trim() ?? string.Empty;
                if (id.Length == 0) continue;
                if (value < 0) throw new InvalidDataException($"slot_overrides 中 {id} 的槽位不能为负数：{value}");
                overrides[id] = value;
            }
        }
        var mirrors = new Dictionary<int, int[]>();
        if (dto.Mirrors != null)
        {
            foreach (var (key, value) in dto.Mirrors)
            {
                if (!int.TryParse(key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int source) || source < 0)
                    throw new InvalidDataException($"mirrors 键必须是非负整数槽位：{key}");
                mirrors[source] = value;
            }
        }
        string[] unlit = dto.Unlit == null
            ? Array.Empty<string>()
            : dto.Unlit.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return (overrides, mirrors, unlit);
    }

    private static bool IsTopLeft(LayoutDto dto) => string.Equals(dto.CoordOrigin, "topLeft", StringComparison.OrdinalIgnoreCase);

    private static float CoordX(LayoutDto dto, LedDto key) =>
        IsTopLeft(dto) ? (key.X + key.Width * 0.5f) / dto.Width : key.X;

    private static float CoordY(LayoutDto dto, LedDto key) =>
        IsTopLeft(dto) ? (key.Y + key.Height * 0.5f) / dto.Height : key.Y;

    // 按按键顶边（而非中心）归行，避免加高键（如小键盘 + / Enter）把一行拆成两行。
    private static float RowAnchorY(LayoutDto dto, LedDto key) =>
        IsTopLeft(dto) ? key.Y / dto.Height : key.Y;

    private static float CoordW(LayoutDto dto, LedDto key) =>
        IsTopLeft(dto) ? key.Width / dto.Width : key.Width > 0 ? key.Width : 1f;

    private static float CoordH(LayoutDto dto, LedDto key) =>
        IsTopLeft(dto) ? key.Height / dto.Height : key.Height > 0 ? key.Height : 1f;

    private static ZoneInfo[] BuildZones(ZoneDto[]? dto)
    {
        if (dto != null && dto.Length > 0)
        {
            var zones = new ZoneInfo[Math.Min(dto.Length, 16)];
            for (int i = 0; i < zones.Length; i++)
                zones[i] = new ZoneInfo(i, string.IsNullOrEmpty(dto[i].Name) ? $"分区 {i + 1}" : dto[i].Name);
            return zones;
        }
        return
        [
            new ZoneInfo(0, "分区 1"), new ZoneInfo(1, "分区 2"),
            new ZoneInfo(2, "分区 3"), new ZoneInfo(3, "分区 4"),
        ];
    }

    internal sealed class LayoutDto
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public float UnitsW { get; set; }
        public float UnitsH { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
        public string? CoordOrigin { get; set; }
        public ZoneDto[]? Zones { get; set; }
        public RowDto[]? Rows { get; set; }
        public LedDto[]? Leds { get; set; }
        [JsonPropertyName("slot_overrides")]
        public Dictionary<string, int>? SlotOverrides { get; set; }
        [JsonPropertyName("mirrors")]
        [JsonConverter(typeof(MirrorMapJsonConverter))]
        public Dictionary<string, int[]>? Mirrors { get; set; }
        [JsonPropertyName("unlit")]
        public string[]? Unlit { get; set; }
    }

    internal sealed class LedDto
    {
        public int Index { get; set; }
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public float X { get; set; }
        public float Y { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
        public int Zone { get; set; } = -1;
        public int Row { get; set; } = -1;
    }

    internal sealed class ZoneDto
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    internal sealed class RowDto
    {
        public float Y { get; set; }
        public KeyDto[]? Keys { get; set; }
    }

    internal sealed class KeyDto
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public float X { get; set; }
        public float W { get; set; } = 1f;
        public int Zone { get; set; } = -1;
    }
}

/// <summary>布局与校准补丁共用的一对多 mirrors 映射：单目标写整数，多目标写整数数组。</summary>
internal sealed class MirrorMapJsonConverter : JsonConverter<Dictionary<string, int[]>>
{
    public override Dictionary<string, int[]> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("mirrors 必须是对象（键为源槽位，值为目标槽位或目标槽位数组）");
        var map = new Dictionary<string, int[]>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return map;
            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException("mirrors 必须由槽位键值对组成");
            string key = reader.GetString() ?? string.Empty;
            reader.Read();
            map[key] = ReadTargets(ref reader, key);
        }
        throw new JsonException("mirrors 对象未正常结束");
    }

    private static int[] ReadTargets(ref Utf8JsonReader reader, string key)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            int target = ReadOffset(ref reader, key);
            return [target];
        }
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException($"mirrors[{key}] 必须是整数槽位或整数槽位数组");
        var targets = new List<int>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                if (targets.Count == 0) throw new JsonException($"mirrors[{key}] 不能为空数组");
                return targets.Distinct().ToArray();
            }
            if (reader.TokenType != JsonTokenType.Number)
                throw new JsonException($"mirrors[{key}] 数组元素必须是整数槽位");
            int target = ReadOffset(ref reader, key);
            if (!targets.Contains(target)) targets.Add(target);
        }
        throw new JsonException($"mirrors[{key}] 数组未正常结束");
    }

    private static int ReadOffset(ref Utf8JsonReader reader, string key)
    {
        if (!reader.TryGetInt32(out int value) || value < 0)
            throw new JsonException($"mirrors[{key}] 的槽位必须是非负整数");
        return value;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<string, int[]> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (key, targets) in value)
        {
            writer.WritePropertyName(key);
            int[] clean = (targets ?? Array.Empty<int>()).Distinct().ToArray();
            if (clean.Length == 1)
            {
                writer.WriteNumberValue(clean[0]);
                continue;
            }
            writer.WriteStartArray();
            foreach (int target in clean) writer.WriteNumberValue(target);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(KeyboardLayout.LayoutDto))]
internal sealed partial class KeyboardLayoutJsonContext : JsonSerializerContext;
