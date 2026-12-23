using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>发现并读取发布包 / 仓库 layouts/ 目录中的内置布局 JSON。</summary>
internal static class LayoutLibrary
{
    public static string? FindLayoutsDirectory()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "layouts");
                if (Directory.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
        }
        return null;
    }

    public static IReadOnlyList<KeyboardLayout> LoadBuiltIn()
    {
        string? directory = FindLayoutsDirectory();
        if (directory == null) return Array.Empty<KeyboardLayout>();
        var list = new List<KeyboardLayout>();
        foreach (string file in Directory.GetFiles(directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                list.Add(KeyboardLayout.LoadFile(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                /* 跳过无效布局文件 */
            }
        }
        return list;
    }

    public static bool TryLoadBuiltIn(string id, out KeyboardLayout? layout)
    {
        layout = null;
        string clean = (id ?? string.Empty).Trim();
        if (clean.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^5];
        if (clean.Length == 0) return false;
        foreach (char ch in clean)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.')) return false;
        }
        string? directory = FindLayoutsDirectory();
        if (directory == null) return false;
        string path = Path.Combine(directory, clean + ".json");
        if (!File.Exists(path)) return false;
        try
        {
            layout = KeyboardLayout.LoadFile(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
