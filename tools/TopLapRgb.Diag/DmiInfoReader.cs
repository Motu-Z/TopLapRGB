using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace TopLapRgb.Diag;

internal sealed record DmiInfo(
    string? BoardManufacturer,
    string? BoardProduct,
    string? SystemManufacturer,
    string? SystemModel,
    string? Board,
    string? Error,
    string? BiosVersion = null);

internal static class DmiInfoReader
{
    private const string BiosRegistryPath = @"HARDWARE\DESCRIPTION\System\BIOS";
    private const string QueryScript = """
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $ErrorActionPreference = 'Stop'
        try {
          $b = Get-CimInstance -ClassName Win32_BaseBoard -ErrorAction Stop | Select-Object -First 1
          $c = Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction Stop | Select-Object -First 1
          [pscustomobject]@{
            board_manufacturer = [string]$b.Manufacturer
            board_product = [string]$b.Product
            system_manufacturer = [string]$c.Manufacturer
            system_model = [string]$c.Model
          } | ConvertTo-Json -Compress
        } catch {
          Write-Error $_.Exception.Message
          exit 1
        }
        """;

    public static DmiInfo Read()
    {
        try
        {
            var startInfo = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add(QueryScript);
            using var process = Process.Start(startInfo);
            if (process == null) return Empty("无法启动 powershell.exe");
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(8000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return Empty("DMI 查询超时");
            }
            string output = outputTask.GetAwaiter().GetResult().Trim().TrimStart('\uFEFF');
            string error = errorTask.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                return Empty(string.IsNullOrWhiteSpace(error) ? $"DMI 查询失败（退出码 {process.ExitCode}）" : error);
            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            string? boardManufacturer = ReadString(root, "board_manufacturer");
            string? boardProduct = ReadString(root, "board_product");
            string? systemManufacturer = ReadString(root, "system_manufacturer");
            string? systemModel = ReadString(root, "system_model");
            return new DmiInfo(boardManufacturer, boardProduct, systemManufacturer, systemModel, Combine(boardManufacturer, boardProduct), null, ReadBiosVersion());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Empty(ex.Message);
        }
    }

    private static DmiInfo Empty(string error) => new(null, null, null, null, null, error, ReadBiosVersion());

    private static string? ReadBiosVersion()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(BiosRegistryPath, writable: false);
            object? raw = key?.GetValue("BIOSVersion");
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
        catch
        {
            return null;
        }
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        string? text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static string? Combine(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first)) return string.IsNullOrWhiteSpace(second) ? null : second;
        if (string.IsNullOrWhiteSpace(second)) return first;
        return first + " " + second;
    }
}
