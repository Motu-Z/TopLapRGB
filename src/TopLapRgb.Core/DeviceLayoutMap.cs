using System.Text.Json;

namespace TopLapRgb.Core;

/// <summary>按 DMI 主板标识从 devices.json 选布局 profile；仅用于自动布局，不参与写入判定。</summary>
public static class DeviceLayoutMap
{
    public static string? ResolveProfile(string? devicesJson, string? dmiBoard, Func<string, bool>? layoutExists = null)
    {
        if (string.IsNullOrWhiteSpace(devicesJson) || string.IsNullOrWhiteSpace(dmiBoard)) return null;
        try
        {
            using var document = JsonDocument.Parse(devicesJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("devices", out var devices)
                || devices.ValueKind != JsonValueKind.Array)
                return null;
            string board = dmiBoard.Trim();
            foreach (var entry in devices.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !MatchesBoard(entry, board)) continue;
                string? profile = ReadString(entry, "profile");
                if (string.IsNullOrEmpty(profile)) continue;
                profile = Path.GetFileName(profile);
                if (layoutExists != null && !layoutExists(profile)) continue;
                return profile;
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool MatchesBoard(JsonElement entry, string board)
    {
        string? single = ReadString(entry, "dmi_board");
        bool hasSingle = single != null;
        bool hasList = false;
        bool listMatched = false;
        if (entry.TryGetProperty("dmi_boards", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                string? candidate = item.GetString()?.Trim();
                if (string.IsNullOrEmpty(candidate)) continue;
                hasList = true;
                if (string.Equals(candidate, board, StringComparison.OrdinalIgnoreCase)) listMatched = true;
            }
        }
        if (!hasSingle && !hasList) return false;
        if (hasSingle && !string.Equals(single, board, StringComparison.OrdinalIgnoreCase)) return false;
        return !hasList || listMatched;
    }

    private static string? ReadString(JsonElement entry, string name)
    {
        if (!entry.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        string? text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}
