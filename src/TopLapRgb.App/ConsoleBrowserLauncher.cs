using System.Diagnostics;
using Microsoft.Win32;

namespace TopLapRgb.App;

internal static class ConsoleBrowserLauncher
{
    private static readonly (string ExeName, string[] FallbackRelativePaths)[] AppWindowBrowsers =
    [
        ("msedge.exe", [@"Microsoft\Edge\Application\msedge.exe"]),
        ("chrome.exe", [@"Google\Chrome\Application\chrome.exe"]),
    ];

    public static void Open(string url, bool openInAppWindow, Action<string>? log = null)
    {
        if (openInAppWindow && TryOpenInAppWindow(url, log))
            return;

        OpenDefaultBrowser(url, log);
    }

    private static bool TryOpenInAppWindow(string url, Action<string>? log)
    {
        foreach (var (exeName, relativePaths) in AppWindowBrowsers)
        {
            string? exePath = FindBrowserExecutable(exeName, relativePaths);
            if (string.IsNullOrEmpty(exePath)) continue;

            try
            {
                var psi = new ProcessStartInfo(exePath)
                {
                    UseShellExecute = false,
                };
                psi.ArgumentList.Add($"--app={url}");
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"独立窗口启动失败（{exeName}）：{ex.Message}，将尝试其他浏览器或回退默认浏览器");
            }
        }
        return false;
    }

    private static void OpenDefaultBrowser(string url, Action<string>? log)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            log?.Invoke($"无法自动打开浏览器: {ex.Message}");
        }
    }

    private static string? FindBrowserExecutable(string exeName, string[] relativePaths)
    {
        string registrySubKey = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}";
        foreach (RegistryKey root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(registrySubKey);
                string? value = key?.GetValue(null) as string;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    string candidate = value.Trim().Trim('"');
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch
            {
                // 忽略注册表读取失败，继续尝试常见安装路径
            }
        }

        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ];

        foreach (string baseDir in roots)
        {
            if (string.IsNullOrWhiteSpace(baseDir)) continue;
            foreach (string rel in relativePaths)
            {
                string candidate = Path.Combine(baseDir, rel);
                if (File.Exists(candidate)) return candidate;
            }
        }

        return null;
    }
}
