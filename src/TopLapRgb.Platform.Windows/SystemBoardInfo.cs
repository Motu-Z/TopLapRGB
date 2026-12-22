using Microsoft.Win32;

namespace TopLapRgb.Platform.Windows;

/// <summary>读取 SMBIOS 主板标识，拼接格式与 Diag 的 Win32_BaseBoard（Manufacturer + Product）一致。</summary>
public static class SystemBoardInfo
{
    private const string BiosKey = @"HARDWARE\DESCRIPTION\System\BIOS";

    public sealed record SystemContext(string? DmiBoard, string? SystemModel, string? BiosVersion);

    public static string? ReadBoard() => ReadSystemContext().DmiBoard;

    public static SystemContext ReadSystemContext()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(BiosKey);
            if (key == null) return new SystemContext(null, null, null);
            string? maker = ReadString(key, "BaseBoardManufacturer");
            string? product = ReadString(key, "BaseBoardProduct");
            string? systemModel = ReadString(key, "SystemProductName");
            string? biosVersion = ReadString(key, "BIOSVersion");
            string? board = string.IsNullOrEmpty(maker)
                ? (string.IsNullOrEmpty(product) ? null : product)
                : (string.IsNullOrEmpty(product) ? maker : maker + " " + product);
            return new SystemContext(board, systemModel, biosVersion);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new SystemContext(null, null, null);
        }
    }

    private static string? ReadString(RegistryKey key, string name)
    {
        object? raw = key.GetValue(name);
        if (raw is string text)
        {
            string trimmed = text.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }
        if (raw is string[] lines)
        {
            string joined = string.Join(" ", lines.Select(s => s?.Trim()).Where(s => !string.IsNullOrEmpty(s)));
            return joined.Length == 0 ? null : joined;
        }
        return null;
    }
}
