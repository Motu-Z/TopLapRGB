using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using TopLapRgb.Core;

namespace TopLapRgb.App;

internal static class ConsoleBrowserLauncher
{
    internal const string ConsoleWindowTitle = "TopLapRGB";
    private const int SwShowMaximized = 3;
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const int LaunchWaitMs = 8000;
    private const int FastPollMs = 20;
    private const int FastPollWindowMs = 2000;
    private const int SlowPollMs = 100;
    private const int RestoreSettleMs = 2000;
    private static int _restoreInFlight;

    public static bool IsRestoringWindow => Volatile.Read(ref _restoreInFlight) > 0;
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

    public static void Open(string url, bool openInAppWindow, WindowPlacementState? savedPlacement, Action<string>? log = null)
    {
        if (openInAppWindow && TryOpenInAppWindow(url, savedPlacement, log))
            return;

        OpenDefaultBrowser(url, log);
    }

    /// <summary>查找可见的控制台窗口；不激活，供位置采样与保存使用。</summary>
    public static IntPtr TryFindConsoleWindow(string exactTitle)
    {
        IntPtr found = IntPtr.Zero;
        try
        {
            EnumWindows((hwnd, _) =>
            {
                if (!IsConsoleWindow(hwnd, exactTitle)) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
        }
        catch
        {
        }
        return found;
    }

    public static WindowPlacementState? CapturePlacement(string exactTitle)
    {
        IntPtr hwnd = TryFindConsoleWindow(exactTitle);
        return hwnd == IntPtr.Zero ? null : WindowPlacementStore.Capture(hwnd);
    }

    public static bool TryActivateExisting(string exactTitle, Action<string>? log = null)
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
            return false;
        }
        if (found == IntPtr.Zero) return false;
        // SW_RESTORE 会把已最大化的窗口还原，这里只还原最小化窗口。
        ShowWindow(found, IsIconic(found) ? SwRestore : SwShow);
        SetForegroundWindow(found);
        return true;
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
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    private static bool TryOpenInAppWindow(string url, WindowPlacementState? savedPlacement, Action<string>? log)
    {
        foreach (var (exeName, relativePaths) in AppWindowBrowsers)
        {
            string? exePath = FindBrowserExecutable(exeName, relativePaths);
            if (string.IsNullOrEmpty(exePath)) continue;

            try
            {
                // 启动参数先尽量贴近目标位置，减少窗口出现后的闪动；已有浏览器进程会忽略这些参数，再由 Win32 摆位兜底。
                var target = WindowPlacementStore.SanitizeForCurrentMonitors(savedPlacement);
                var existing = FindConsoleWindows();
                var psi = new ProcessStartInfo(exePath)
                {
                    UseShellExecute = false,
                };
                psi.ArgumentList.Add($"--app={url}");
                if (target is not null)
                {
                    psi.ArgumentList.Add($"--window-position={target.X},{target.Y}");
                    psi.ArgumentList.Add($"--window-size={target.Width},{target.Height}");
                    if (target.Maximized) psi.ArgumentList.Add("--start-maximized");
                }
                Process.Start(psi);
                Interlocked.Increment(ref _restoreInFlight);
                _ = Task.Run(() => RestoreNewConsoleWindow(existing, target, log));
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"独立窗口启动失败（{exeName}）：{ex.Message}，将尝试其他浏览器或回退默认浏览器");
            }
        }
        return false;
    }

    private static HashSet<IntPtr> FindConsoleWindows()
    {
        var windows = new HashSet<IntPtr>();
        try
        {
            EnumWindows((hwnd, _) =>
            {
                if (IsConsoleWindow(hwnd, ConsoleWindowTitle)) windows.Add(hwnd);
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // 枚举失败时按无历史窗口处理，仅影响新窗口识别。
        }
        return windows;
    }

    private static IntPtr FindNewConsoleWindow(HashSet<IntPtr> existing)
    {
        IntPtr found = IntPtr.Zero;
        try
        {
            EnumWindows((hwnd, _) =>
            {
                if (existing.Contains(hwnd) || !IsConsoleWindow(hwnd, ConsoleWindowTitle)) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
        }
        catch
        {
        }
        return found;
    }

    private static bool IsConsoleWindow(IntPtr hwnd, string exactTitle)
    {
        if (!IsWindowVisible(hwnd)) return false;
        int length = GetWindowTextLengthW(hwnd);
        if (length <= 0) return false;
        var title = new StringBuilder(length + 1);
        GetWindowTextW(hwnd, title, title.Capacity);
        return IsConsoleTitle(title.ToString(), exactTitle) && IsBrowserWindow(hwnd);
    }

    private static void RestoreNewConsoleWindow(HashSet<IntPtr> existing, WindowPlacementState? target, Action<string>? log)
    {
        try
        {
            IntPtr window = IntPtr.Zero;
            long start = Environment.TickCount64;
            long deadline = start + LaunchWaitMs;
            while (Environment.TickCount64 < deadline)
            {
                window = FindNewConsoleWindow(existing);
                if (window != IntPtr.Zero) break;
                // 刚启动的这两秒内浏览器随时可能出窗，加密轮询尽早接管。
                Thread.Sleep(Environment.TickCount64 - start < FastPollWindowMs ? FastPollMs : SlowPollMs);
            }
            if (window == IntPtr.Zero) return;

            if (target is not null)
            {
                // 浏览器首帧/会话恢复可能在窗口显示后再次改写位置；高频校正，命中后立即停止。
                long settleDeadline = Environment.TickCount64 + RestoreSettleMs;
                while (Environment.TickCount64 < settleDeadline && IsWindow(window))
                {
                    if (WindowPlacementStore.Matches(window, target)) return;
                    WindowPlacementStore.Apply(window, target);
                    Thread.Sleep(FastPollMs);
                }
                if (IsWindow(window) && !WindowPlacementStore.Matches(window, target))
                    log?.Invoke("控制台独立窗口位置未能完全恢复，将保持浏览器当前尺寸");
                return;
            }

            // 首次运行无保存记录时沿用默认最大化。
            for (int i = 0; i < 8 && IsWindow(window); i++)
            {
                if (IsZoomed(window)) return;
                ShowWindow(window, SwShowMaximized);
                Thread.Sleep(150);
            }
            if (IsWindow(window) && !IsZoomed(window))
                log?.Invoke("控制台独立窗口未能最大化，将保持浏览器记忆的尺寸");
        }
        catch (Exception ex)
        {
            log?.Invoke("控制台窗口位置恢复失败：" + ex.Message);
        }
        finally
        {
            Interlocked.Decrement(ref _restoreInFlight);
        }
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
