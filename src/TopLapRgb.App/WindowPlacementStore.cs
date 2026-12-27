using System.Runtime.InteropServices;
using TopLapRgb.Core;

namespace TopLapRgb.App;

/// <summary>物理像素下的窗口矩形。</summary>
internal readonly record struct WindowRect(int X, int Y, int Width, int Height);

/// <summary>
/// 独立控制台窗口由浏览器进程持有，只能经 Win32 读写外部窗口矩形。
/// 落盘与还原统一使用物理像素；最小尺寸按目标显示器 DPI 从 DIP 换算。
/// </summary>
internal static class WindowPlacementStore
{
    public const int MinWidthDip = 420;
    public const int MinHeightDip = 600;

    private const int SuspiciousCoordinate = -30000;
    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;
    private const int SwShowMaximized = 3;
    private const int SwRestore = 9;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const int MatchTolerance = 2;

    public static int ScaleDip(int dip, uint dpi)
    {
        uint effective = dpi > 0 ? dpi : 96;
        return Math.Max(1, (int)Math.Round(dip * (effective / 96.0), MidpointRounding.AwayFromZero));
    }

    // 纯函数：拒绝最小化哨兵坐标与非法宽高，夹入工作区并满足最小尺寸。
    internal static WindowRect? ClampToWorkArea(WindowRect raw, int workLeft, int workTop, int workRight, int workBottom, int minWidth, int minHeight)
    {
        if (raw.Width <= 0 || raw.Height <= 0) return null;
        if (raw.X <= SuspiciousCoordinate || raw.Y <= SuspiciousCoordinate) return null;
        int workWidth = workRight - workLeft;
        int workHeight = workBottom - workTop;
        if (workWidth <= 0 || workHeight <= 0) return null;

        int width = Math.Clamp(raw.Width, Math.Min(minWidth, workWidth), workWidth);
        int height = Math.Clamp(raw.Height, Math.Min(minHeight, workHeight), workHeight);
        int x = Math.Clamp(raw.X, workLeft, workRight - width);
        int y = Math.Clamp(raw.Y, workTop, workBottom - height);
        return new WindowRect(x, y, width, height);
    }

    internal static WindowPlacementState? Sanitize(WindowPlacementState raw, int workLeft, int workTop, int workRight, int workBottom, int minWidth, int minHeight)
    {
        if (ClampToWorkArea(new WindowRect(raw.X, raw.Y, raw.Width, raw.Height),
                workLeft, workTop, workRight, workBottom, minWidth, minHeight) is not { } rect) return null;
        return new WindowPlacementState
        {
            X = rect.X,
            Y = rect.Y,
            Width = rect.Width,
            Height = rect.Height,
            Maximized = raw.Maximized,
        };
    }

    /// <summary>按当前显示器与 DPI 校正已保存的位置；完全无效或最小化记录返回 null。</summary>
    public static WindowPlacementState? SanitizeForCurrentMonitors(WindowPlacementState? saved)
    {
        if (saved == null) return null;
        var raw = new WindowRect(saved.X, saved.Y, saved.Width, saved.Height);
        if (raw.Width <= 0 || raw.Height <= 0 || raw.X <= SuspiciousCoordinate || raw.Y <= SuspiciousCoordinate) return null;
        var rect = ToNativeRect(raw);
        if (!TryGetMonitorWorkArea(rect, out Rect work, out uint dpi)) return null;
        return Sanitize(saved, work.Left, work.Top, work.Right, work.Bottom,
            ScaleDip(MinWidthDip, dpi), ScaleDip(MinHeightDip, dpi));
    }

    /// <summary>读取窗口当前正常矩形与最大化状态；最小化、不可见或无效值返回 null。</summary>
    public static WindowPlacementState? Capture(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return null;
        bool maximized = IsZoomed(hwnd);
        if (maximized)
        {
            var placement = new WindowPlacement { length = Marshal.SizeOf<WindowPlacement>() };
            if (!GetWindowPlacement(hwnd, ref placement)) return null;
            return NormalizeCapture(placement.rcNormalPosition, maximized);
        }
        return GetWindowRect(hwnd, out Rect rect) ? NormalizeCapture(rect, false) : null;
    }

    private static WindowPlacementState? NormalizeCapture(Rect rect, bool maximized)
    {
        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0 || rect.Left <= SuspiciousCoordinate || rect.Top <= SuspiciousCoordinate) return null;
        var raw = new WindowRect(rect.Left, rect.Top, width, height);
        if (!TryGetMonitorWorkArea(rect, out Rect work, out uint dpi)) return null;
        var clamped = ClampToWorkArea(raw, work.Left, work.Top, work.Right, work.Bottom,
            ScaleDip(MinWidthDip, dpi), ScaleDip(MinHeightDip, dpi));
        if (clamped is not { } r) return null;
        return new WindowPlacementState
        {
            X = r.X,
            Y = r.Y,
            Width = r.Width,
            Height = r.Height,
            Maximized = maximized,
        };
    }

    /// <summary>还原保存的矩形与最大化状态。窗口已匹配时不重复摆位，避免首帧抖动。</summary>
    public static bool Apply(IntPtr hwnd, WindowPlacementState? saved)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || SanitizeForCurrentMonitors(saved) is not { } target) return false;
        if (Matches(hwnd, target)) return true;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
        if (IsZoomed(hwnd)) ShowWindow(hwnd, SwRestore);
        SetWindowPos(hwnd, IntPtr.Zero, target.X, target.Y, target.Width, target.Height, SwpNoZOrder | SwpNoActivate);
        if (target.Maximized) ShowWindow(hwnd, SwShowMaximized);
        return true;
    }

    public static bool Matches(IntPtr hwnd, WindowPlacementState saved)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || IsIconic(hwnd)) return false;
        if (IsZoomed(hwnd) != saved.Maximized) return false;
        WindowRect? actual = saved.Maximized ? ReadNormalRect(hwnd) : ReadWindowRect(hwnd);
        return actual is { } a
            && Math.Abs(a.X - saved.X) <= MatchTolerance
            && Math.Abs(a.Y - saved.Y) <= MatchTolerance
            && Math.Abs(a.Width - saved.Width) <= MatchTolerance
            && Math.Abs(a.Height - saved.Height) <= MatchTolerance;
    }

    /// <summary>拖动窗口小于最小尺寸时拉回最小宽度/高度（按窗口所在显示器 DPI）。</summary>
    public static bool EnforceMinimum(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowVisible(hwnd) || IsIconic(hwnd) || IsZoomed(hwnd)) return false;
        if (!GetWindowRect(hwnd, out Rect rect)) return false;
        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0 || rect.Left <= SuspiciousCoordinate || rect.Top <= SuspiciousCoordinate) return false;
        if (!TryGetMonitorWorkArea(rect, out Rect work, out uint dpi)) return false;
        int workWidth = work.Right - work.Left;
        int workHeight = work.Bottom - work.Top;
        int minWidth = ScaleDip(MinWidthDip, dpi);
        int minHeight = ScaleDip(MinHeightDip, dpi);
        int targetWidth = Math.Min(workWidth, Math.Max(width, minWidth));
        int targetHeight = Math.Min(workHeight, Math.Max(height, minHeight));
        if (targetWidth == width && targetHeight == height) return false;
        int x = Math.Clamp(rect.Left, work.Left, Math.Max(work.Left, work.Right - targetWidth));
        int y = Math.Clamp(rect.Top, work.Top, Math.Max(work.Top, work.Bottom - targetHeight));
        return SetWindowPos(hwnd, IntPtr.Zero, x, y, targetWidth, targetHeight, SwpNoZOrder | SwpNoActivate);
    }

    private static WindowRect? ReadNormalRect(IntPtr hwnd)
    {
        var placement = new WindowPlacement { length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(hwnd, ref placement)) return null;
        var r = placement.rcNormalPosition;
        return new WindowRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private static WindowRect? ReadWindowRect(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out Rect r)) return null;
        return new WindowRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private static bool TryGetMonitorWorkArea(Rect rect, out Rect work, out uint dpi)
    {
        work = default;
        dpi = 96;
        IntPtr monitor = MonitorFromRect(ref rect, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
            monitor = MonitorFromPoint(new Point { X = 0, Y = 0 }, MonitorDefaultToPrimary);
        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfoW(monitor, ref info)) return false;
        work = info.rcWork;
        dpi = ReadDpi(monitor);
        return true;
    }

    private static uint ReadDpi(IntPtr monitor)
    {
        try
        {
            if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX > 0) return dpiX;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
        try
        {
            uint systemDpi = GetDpiForSystem();
            if (systemDpi > 0) return systemDpi;
        }
        catch (EntryPointNotFoundException)
        {
        }
        return 96;
    }

    private static Rect ToNativeRect(WindowRect rect) => new()
    {
        Left = rect.X,
        Top = rect.Y,
        Right = rect.X + rect.Width,
        Bottom = rect.Y + rect.Height,
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int length;
        public int flags;
        public int showCmd;
        public Point ptMinPosition;
        public Point ptMaxPosition;
        public Rect rcNormalPosition;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr hwnd, ref WindowPlacement placement);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref Rect rect, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}
