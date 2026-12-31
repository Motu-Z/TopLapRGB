using System.Runtime.InteropServices;
using System.Text;
using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public enum ScreenTargetFailure
{
    None,
    WindowNotFound,
    WindowMinimized,
    RegionEmpty,
}

public readonly record struct WindowProbeResult(bool Exists, bool Visible, bool Minimized, int X, int Y, int Width, int Height);

public readonly record struct ScreenWindowInfo(long Handle, string Title);

/// <summary>把屏幕同步目标（全屏 / 窗口 / ROI）解析为显示坐标系里的裁剪矩形。</summary>
public static class ScreenTargetResolver
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    public static ScreenRect GetVirtualScreenRect()
    {
        int x = GetSystemMetrics(SmXVirtualScreen);
        int y = GetSystemMetrics(SmYVirtualScreen);
        int w = GetSystemMetrics(SmCxVirtualScreen);
        int h = GetSystemMetrics(SmCyVirtualScreen);
        if (w <= 0 || h <= 0)
        {
            x = 0;
            y = 0;
            w = GetSystemMetrics(0);
            h = GetSystemMetrics(1);
        }
        return new ScreenRect(x, y, Math.Max(1, w), Math.Max(1, h));
    }

    public static ScreenRect Resolve(ScreenSettings? target, ScreenRect display, out ScreenTargetFailure failure) =>
        Resolve(target, display, ProbeWindow, ProbeForegroundWindow, out failure);

    internal static ScreenRect Resolve(ScreenSettings? target, ScreenRect display, Func<long, WindowProbeResult> probe, out ScreenTargetFailure failure) =>
        Resolve(target, display, probe, () => default, out failure);

    internal static ScreenRect Resolve(ScreenSettings? target, ScreenRect display, Func<long, WindowProbeResult> probe, Func<WindowProbeResult> foreground, out ScreenTargetFailure failure)
    {
        failure = ScreenTargetFailure.None;
        if (display.IsEmpty)
        {
            failure = ScreenTargetFailure.RegionEmpty;
            return default;
        }

        string mode = LightingOptions.NormalizeScreenTargetMode(target?.Mode);
        if (mode == LightingOptions.ScreenModeRoi)
        {
            var roi = (target?.Roi ?? new ScreenRoi()).Normalize();
            int x = display.X + (int)Math.Floor(roi.X * display.Width);
            int y = display.Y + (int)Math.Floor(roi.Y * display.Height);
            int right = display.X + (int)Math.Ceiling((roi.X + roi.W) * display.Width);
            int bottom = display.Y + (int)Math.Ceiling((roi.Y + roi.H) * display.Height);
            var region = Clip(new ScreenRect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y)), display);
            if (region.IsEmpty)
            {
                failure = ScreenTargetFailure.RegionEmpty;
                return default;
            }
            return region;
        }

        if (mode == LightingOptions.ScreenModeWindow)
        {
            long handle = target?.WindowHandle ?? 0;
            var info = handle > 0 ? probe(handle) : foreground();
            if (!info.Exists || !info.Visible)
            {
                failure = ScreenTargetFailure.WindowNotFound;
                return default;
            }
            if (info.Minimized)
            {
                failure = ScreenTargetFailure.WindowMinimized;
                return default;
            }
            var region = Clip(new ScreenRect(info.X, info.Y, info.Width, info.Height), display);
            if (region.IsEmpty)
            {
                failure = ScreenTargetFailure.RegionEmpty;
                return default;
            }
            return region;
        }

        return display;
    }

    private static ScreenRect Clip(ScreenRect rect, ScreenRect bounds)
    {
        int x0 = Math.Max(rect.X, bounds.X);
        int y0 = Math.Max(rect.Y, bounds.Y);
        int x1 = Math.Min(rect.Right, bounds.Right);
        int y1 = Math.Min(rect.Bottom, bounds.Bottom);
        return x1 <= x0 || y1 <= y0 ? default : new ScreenRect(x0, y0, x1 - x0, y1 - y0);
    }

    private static WindowProbeResult ProbeForegroundWindow()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || ShellWindowFilter.IsShell(hwnd)) return default;
        return ProbeWindow(hwnd.ToInt64());
    }

    private static WindowProbeResult ProbeWindow(long handle)
    {
        IntPtr hwnd = new(handle);
        if (!IsWindow(hwnd) || !IsWindowVisible(hwnd)) return default;
        if (IsIconic(hwnd)) return new WindowProbeResult(true, true, true, 0, 0, 0, 0);
        if (!GetWindowRect(hwnd, out RECT rect)) return default;
        return new WindowProbeResult(true, true, false, rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
}

/// <summary>桌面壳/任务栏等窗口类名过滤。</summary>
internal static class ShellWindowFilter
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "ApplicationManager_DesktopShellWindow",
        "DV2ControlHost",
        "ForegroundStaging",
    };

    public static bool IsShell(IntPtr hwnd)
    {
        var buffer = new StringBuilder(64);
        GetClassName(hwnd, buffer, buffer.Capacity);
        return ShellClasses.Contains(buffer.ToString());
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);
}

/// <summary>按需枚举可见顶层窗口（过滤无标题、最小化、工具窗口与系统壳窗口）。</summary>
public static class ScreenWindowEnumerator
{
    private const int MaxWindows = 200;
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;

    public static IReadOnlyList<ScreenWindowInfo> Enumerate()
    {
        var windows = new List<ScreenWindowInfo>();
        int ownPid = Environment.ProcessId;
        EnumWindowsProc callback = (hwnd, _) =>
        {
            if (windows.Count >= MaxWindows) return false;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            if ((GetWindowLong(hwnd, GwlExStyle) & WsExToolWindow) != 0) return true;
            int length = GetWindowTextLength(hwnd);
            if (length <= 0) return true;
            var titleBuffer = new StringBuilder(Math.Min(length + 1, 256));
            GetWindowText(hwnd, titleBuffer, titleBuffer.Capacity);
            string title = titleBuffer.ToString().Trim();
            if (title.Length == 0) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)ownPid) return true;
            if (ShellWindowFilter.IsShell(hwnd)) return true;
            if (!GetWindowRect(hwnd, out RECT rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return true;
            windows.Add(new ScreenWindowInfo(hwnd.ToInt64(), title));
            return true;
        };
        EnumWindows(callback, IntPtr.Zero);
        return windows;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
}
