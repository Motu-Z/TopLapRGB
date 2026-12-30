using System.Globalization;
using System.Text.Json;
using TopLapRgb.Core;

namespace TopLapRgb.Diag;

internal sealed record LayoutInspection(LayoutReport Report, IReadOnlyList<string> PresentParameters, IReadOnlyList<string> MissingParameters);

internal static class LayoutInspector
{
    public const string DefaultLayoutName = "generic-ansi-104";
    private const double Epsilon = 1e-4;

    private static readonly string[] PhysicalParameterNames = ["phys", "hid_offset", "aux_offsets"];

    public static LayoutInspection Inspect(string repositoryRoot, string requestedName, Func<string, int?>? keyOffset = null)
    {
        string fileName = NormalizeFileName(requestedName);
        string relativePath = "layouts/" + fileName;
        string fullPath = Path.Combine(repositoryRoot, "layouts", fileName);
        if (!File.Exists(fullPath)) return Failed(requestedName, relativePath, "未找到布局文件：" + relativePath);

        string raw;
        KeyboardLayout layout;
        try
        {
            raw = File.ReadAllText(fullPath);
            layout = KeyboardLayout.LoadFile(fullPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Failed(requestedName, relativePath, ex.Message);
        }

        var present = new HashSet<string>(StringComparer.Ordinal);
        var duplicateIndices = new List<int>();
        var outOfRange = new List<string>();
        string? rawError = null;
        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = document.RootElement;
            foreach (string parameter in PhysicalParameterNames)
            {
                if (TryGetPropertyIgnoreCase(root, parameter, out _)) present.Add(parameter);
            }
            if (TryGetPropertyIgnoreCase(root, "template", out _))
                ValidateResolved(layout, duplicateIndices, outOfRange);
            else
                ValidateRaw(root, duplicateIndices, outOfRange);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            rawError = ex.Message;
        }

        var zones = layout.Zones.Select(z => new ZoneReport(z.Id, z.Name)).ToArray();
        float xMin = float.MaxValue, xMax = float.MinValue, yMin = float.MaxValue, yMax = float.MinValue;
        foreach (var led in layout.Leds)
        {
            if (led.X < xMin) xMin = led.X;
            if (led.X > xMax) xMax = led.X;
            if (led.Y < yMin) yMin = led.Y;
            if (led.Y > yMax) yMax = led.Y;
        }

        var candidates = new Dictionary<string, int>(StringComparer.Ordinal);
        var unmapped = new List<string>();
        int mapped = 0;
        foreach (var led in layout.Leds)
        {
            if (keyOffset == null) continue;
            if (keyOffset(led.Id) is int offset)
            {
                mapped++;
                if (!candidates.ContainsKey(led.Id)) candidates[led.Id] = offset;
            }
            else if (!unmapped.Contains(led.Id))
            {
                unmapped.Add(led.Id);
            }
        }

        bool ok = rawError == null && duplicateIndices.Count == 0 && outOfRange.Count == 0;
        var report = new LayoutReport(
            requestedName,
            relativePath,
            true,
            ok,
            null,
            rawError,
            layout.Leds.Length,
            zones,
            layout.Leds.Length > 0 ? new CoordinateRange(xMin, xMax, yMin, yMax) : null,
            duplicateIndices,
            outOfRange,
            mapped,
            unmapped,
            candidates);
        return new LayoutInspection(report, present.ToArray(), PhysicalParameterNames.Where(p => !present.Contains(p)).ToArray());
    }

    private static LayoutInspection Failed(string requestedName, string relativePath, string error)
    {
        var report = new LayoutReport(
            requestedName, relativePath, false, false, error, null, null, Array.Empty<ZoneReport>(), null,
            Array.Empty<int>(), Array.Empty<string>(), 0, Array.Empty<string>(), new Dictionary<string, int>());
        return new LayoutInspection(report, Array.Empty<string>(), PhysicalParameterNames);
    }

    private static string NormalizeFileName(string requestedName)
    {
        string name = string.IsNullOrWhiteSpace(requestedName) ? DefaultLayoutName : requestedName.Trim();
        if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) name = name[..^5];
        return Path.GetFileName(name) + ".json";
    }

    private static void ValidateResolved(KeyboardLayout layout, List<int> duplicateIndices, List<string> outOfRange)
    {
        var counts = new Dictionary<int, int>();
        foreach (var led in layout.Leds)
        {
            counts.TryGetValue(led.Index, out int count);
            counts[led.Index] = count + 1;
            if (count == 1) duplicateIndices.Add(led.Index);
            double left = led.X - led.Width * 0.5;
            double top = led.Y - led.Height * 0.5;
            if (left < -Epsilon || top < -Epsilon || left + led.Width > layout.Width + Epsilon || top + led.Height > layout.Height + Epsilon)
                outOfRange.Add($"index={led.Index} id={led.Id} x={left:0.####} y={top:0.####} w={led.Width:0.####} h={led.Height:0.####}");
        }
    }

    private static void ValidateRaw(JsonElement root, List<int> duplicateIndices, List<string> outOfRange)
    {
        if (TryGetPropertyIgnoreCase(root, "leds", out var leds) && leds.ValueKind == JsonValueKind.Array)
        {
            double width = GetDouble(root, "width", 1);
            double height = GetDouble(root, "height", 1);
            bool topLeft = TryGetPropertyIgnoreCase(root, "coordOrigin", out var origin) && origin.ValueKind == JsonValueKind.String
                && string.Equals(origin.GetString(), "topLeft", StringComparison.OrdinalIgnoreCase);
            var counts = new Dictionary<int, int>();
            int position = 0;
            foreach (var led in leds.EnumerateArray())
            {
                int? index = null;
                if (TryGetPropertyIgnoreCase(led, "index", out var indexElement) && indexElement.TryGetInt32(out int indexValue))
                {
                    index = indexValue;
                    counts.TryGetValue(indexValue, out int count);
                    counts[indexValue] = count + 1;
                    if (count == 1) duplicateIndices.Add(indexValue);
                }
                string id = TryGetPropertyIgnoreCase(led, "id", out var idElement) && idElement.ValueKind == JsonValueKind.String
                    ? idElement.GetString() ?? $"#{position}"
                    : $"#{position}";
                double x = GetDouble(led, "x", double.NaN);
                double y = GetDouble(led, "y", double.NaN);
                double w = GetDouble(led, "width", double.NaN);
                double h = GetDouble(led, "height", double.NaN);
                if (double.IsNaN(x) || double.IsNaN(y)
                    || (topLeft && (double.IsNaN(w) || double.IsNaN(h) || w <= 0 || h <= 0)))
                {
                    outOfRange.Add($"{(index.HasValue ? $"index={index} " : "")}id={id} 缺少有效坐标");
                    position++;
                    continue;
                }
                bool outside = topLeft
                    ? x < -Epsilon || y < -Epsilon || x + w > width + Epsilon || y + h > height + Epsilon
                    : x < -Epsilon || y < -Epsilon || x > width + Epsilon || y > height + Epsilon;
                if (outside)
                    outOfRange.Add($"{(index.HasValue ? $"index={index} " : "")}id={id} x={x:0.####} y={y:0.####} w={w:0.####} h={h:0.####}");
                position++;
            }
            return;
        }

        if (TryGetPropertyIgnoreCase(root, "rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
        {
            double unitsW = GetDouble(root, "unitsW", 0);
            double unitsH = GetDouble(root, "unitsH", 0);
            if (unitsW <= 0 || unitsH <= 0) return;
            int rowIndex = 0;
            foreach (var row in rows.EnumerateArray())
            {
                double y = GetDouble(row, "y", 0);
                if (!TryGetPropertyIgnoreCase(row, "keys", out var keys) || keys.ValueKind != JsonValueKind.Array)
                {
                    rowIndex++;
                    continue;
                }
                int keyIndex = 0;
                foreach (var key in keys.EnumerateArray())
                {
                    double x = GetDouble(key, "x", 0);
                    double w = GetDouble(key, "w", 1);
                    string id = TryGetPropertyIgnoreCase(key, "id", out var idElement) && idElement.ValueKind == JsonValueKind.String
                        ? idElement.GetString() ?? $"r{rowIndex}k{keyIndex}"
                        : $"r{rowIndex}k{keyIndex}";
                    if (x < -Epsilon || y < -Epsilon || x + w > unitsW + Epsilon || y + 1 > unitsH + Epsilon)
                        outOfRange.Add($"row={rowIndex} key={keyIndex} id={id} x={x:0.####} y={y:0.####} w={w:0.####}");
                    keyIndex++;
                }
                rowIndex++;
            }
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            value = default;
            return false;
        }
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static double GetDouble(JsonElement element, string name, double fallback)
    {
        if (!TryGetPropertyIgnoreCase(element, name, out var value) || value.ValueKind != JsonValueKind.Number) return fallback;
        return value.TryGetDouble(out double parsed) ? parsed : fallback;
    }
}
