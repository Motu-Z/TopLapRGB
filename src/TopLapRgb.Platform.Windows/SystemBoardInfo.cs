using Microsoft.Win32;

namespace TopLapRgb.Platform.Windows;

/// <summary>读取 SMBIOS 主板标识，拼接格式与 Diag 的 Win32_BaseBoard（Manufacturer + Product）一致。</summary>
public static class SystemBoardInfo
{
    private const string BiosKey = @"HARDWARE\DESCRIPTION\System\BIOS";

    public static string? ReadBoard()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(BiosKey);
            if (key == null) return null;
            string? maker = (key.GetValue("BaseBoardManufacturer") as string)?.Trim();
            string? product = (key.GetValue("BaseBoardProduct") as string)?.Trim();
            if (string.IsNullOrEmpty(maker)) return string.IsNullOrEmpty(product) ? null : product;
            if (string.IsNullOrEmpty(product)) return maker;
            return maker + " " + product;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }
}
