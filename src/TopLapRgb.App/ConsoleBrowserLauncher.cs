using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace TopLapRgb.App;

internal static class ConsoleBrowserLauncher
{
    private const int SwRestore = 9;
    private static readonly (string ExeName, string[] FallbackRelativePaths)[] AppWindowBrowsers =
    [
        ("msedge.exe", [@"Microsoft\Edge\Application\msedge.exe"]),
        ("chrome.exe", [@"Google\Chrome\Application\chrome.exe"]),
    ];
    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "chromium",
        "qqbrowser", "360se", "360chrome", "sogouexplorer", "iexplore",
    };

    public static void Open(string url, bool openInAppWindow, Action<string>? log = null)
    {
        if (openInAppWindow && TryOpenInAppWindow(url, log))
            return;

        OpenDefaultBrowser(url, log);
    }

    public static bool TryActivateExisting(string exactTitle, Action<string>? log = null)
    {
        IntPtr found = TryFindExistingWindow(exactTitle, log);
        if (found == IntPtr.Zero) return false;
        ShowWindow(found, SwRestore);
        SetForegroundWindow(found);
        return true;
    }

    // 只查找、不激活：退出前据此保存窗口位置。
    public static IntPtr TryFindExistingWindow(string exactTitle, Action<string>? log = null)
    {
        IntPtr found = IntPtr.Zero;
        try
        {
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                int length = GetWindowTextLengthW(hwnd);
                if (length <= 0) return true;
                var title = new StringBuilder(length + 1);
                GetWindowTextW(hwnd, title, title.Capacity);
                if (!IsConsoleTitle(title.ToString(), exactTitle)) return true;
                if (!IsBrowserWindow(hwnd)) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            log?.Invoke("查找已有浏览器窗口失败：" + ex.Message);
            return IntPtr.Zero;
        }
        return found;
    }

    // 只认控制台窗口标题（--app 窗口为精确标题；普通标签页带 " - 浏览器" 后缀），
    // 剥掉零宽字符后再比对，避免 GitHub 仓库页等含关键字的无关窗口被误激活。
    private static bool IsConsoleTitle(string title, string exactTitle)
    {
        string clean = StripZeroWidth(title);
        return clean.Equals(exactTitle, StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith(exactTitle + " - ", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith(exactTitle + " \u2014 ", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripZeroWidth(string value)
    {
        if (value.IndexOf('\u200B') < 0 && value.IndexOf('\u200C') < 0
            && value.IndexOf('\u200D') < 0 && value.IndexOf('\uFEFF') < 0) return value;
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c is not ('\u200B' or '\u200C' or '\u200D' or '\uFEFF')) sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool IsBrowserWindow(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint processId);
        if (processId == 0 || processId == (uint)Environment.ProcessId) return false;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return BrowserProcessNames.Contains(process.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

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
                if (WindowBoundsStore.LoadSanitized() is { } bounds)
                {
                    psi.ArgumentList.Add($"--window-position={bounds.X},{bounds.Y}");
                    psi.ArgumentList.Add($"--window-size={bounds.Width},{bounds.Height}");
                }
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
