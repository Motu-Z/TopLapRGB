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
    public IReadOnlyDictionary<int, int> Mirrors { get; init; } = EmptyMirrors;
    public IReadOnlyList<string> Unlit { get; init; } = Array.Empty<string>();

    private static readonly Dictionary<string, int> EmptySlotOverrides = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, int> EmptyMirrors = new();

    /// <summary>物理宽高比（宽/高），用于等比例距离计算。</summary>
    public float AspectRatio => Width > 0f && Height > 0f ? Width / Height : 1f;

    public static KeyboardLayout FromJson(string json)
    {
        var dto = JsonSerializer.Deserialize(json, KeyboardLayoutJsonContext.Default.LayoutDto) ?? throw new InvalidDataException("Empty layout JSON.");
        var zones = BuildZones(dto.Zones);
        if (dto.Leds is { Length: > 0 }) return FromNormalized(dto, zones);
        if (dto.Rows == null || dto.Rows.Length == 0) throw new InvalidDataException("Layout has no rows.");
        if (dto.UnitsW <= 0 || dto.UnitsH <= 0) throw new InvalidDataException("Layout units must be positive.");
        var profile = BuildProfile(dto);

        int zoneCount = zones.Length;
        int rowCount = dto.Rows.Length;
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
        if (leds.Count == 0) throw new InvalidDataException("Layout has no keys.");

        return new KeyboardLayout
        {
            Id = dto.Id,
            Name = dto.Name,
            Width = dto.UnitsW,
            Height = dto.UnitsH,
            Zones = zones,
            Leds = leds.ToArray(),
            SlotOverrides = profile.Overrides,
            Mirrors = profile.Mirrors,
            Unlit = profile.Unlit,
        };
    }

    public static KeyboardLayout LoadFile(string path) => FromJson(File.ReadAllText(path));

    private static KeyboardLayout FromNormalized(LayoutDto dto, ZoneInfo[] zones)
    {
        if (dto.Width <= 0 || dto.Height <= 0) throw new InvalidDataException("Layout dimensions must be positive.");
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
            Id = dto.Id,
            Name = dto.Name,
            Width = dto.Width,
            Height = dto.Height,
            Zones = zones,
            Leds = leds,
            SlotOverrides = profile.Overrides,
            Mirrors = profile.Mirrors,
            Unlit = profile.Unlit,
        };
    }

    private static (Dictionary<string, int> Overrides, Dictionary<int, int> Mirrors, string[] Unlit) BuildProfile(LayoutDto dto)
    {
        var overrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (dto.SlotOverrides != null)
        {
            foreach (var (key, value) in dto.SlotOverrides)
            {
                string id = key?.Trim() ?? string.Empty;
                if (id.Length > 0) overrides[id] = value;
            }
        }
        var mirrors = new Dictionary<int, int>();
        if (dto.Mirrors != null)
        {
            foreach (var (key, value) in dto.Mirrors)
            {
                if (int.TryParse(key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int source))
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
        public Dictionary<string, int>? Mirrors { get; set; }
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

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(KeyboardLayout.LayoutDto))]
internal sealed partial class KeyboardLayoutJsonContext : JsonSerializerContext;
