using System.Globalization;
using System.Runtime.InteropServices;

namespace TopLapRgb.App;

internal readonly record struct WindowBounds(int X, int Y, int Width, int Height);

internal static class WindowBoundsStore
{
    public const int MinWidth = 420;
    public const int MinHeight = 640;

    private const uint MonitorDefaultToNull = 0;
    private const uint MonitorDefaultToNearest = 2;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TopLapRgb",
        "window-bounds.txt");

    public static WindowBounds? LoadSanitized()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            string[] parts = File.ReadAllText(FilePath).Trim().Split(',');
            if (parts.Length != 4) return null;
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y) ||
                !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) ||
                !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
                return null;

            var rect = new Rect { Left = x, Top = y, Right = x + Math.Max(w, 1), Bottom = y + Math.Max(h, 1) };
            IntPtr monitor = MonitorFromRect(ref rect, MonitorDefaultToNull);
            if (monitor == IntPtr.Zero) return null; // 坐标完全出屏（副屏已拔）时放弃恢复

            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(monitor, ref info)) return null;

            return Sanitize(new WindowBounds(x, y, w, h),
                info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom);
        }
        catch
        {
            return null;
        }
    }

    // 限制最小尺寸、不超工作区，并把左上角拉回可见区域。
    internal static WindowBounds? Sanitize(WindowBounds raw, int workLeft, int workTop, int workRight, int workBottom)
    {
        int workW = workRight - workLeft;
        int workH = workBottom - workTop;
        if (workW <= 0 || workH <= 0) return null;

        int w = Math.Clamp(raw.Width, Math.Min(MinWidth, workW), workW);
        int h = Math.Clamp(raw.Height, Math.Min(MinHeight, workH), workH);
        int x = Math.Clamp(raw.X, workLeft, workRight - w);
        int y = Math.Clamp(raw.Y, workTop, workBottom - h);
        return new WindowBounds(x, y, w, h);
    }

    // 读取窗口矩形并归一化；不写文件，供定时采样比较用。
    internal static WindowBounds? TryCapture(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || IsIconic(hwnd)) return null; // 最小化窗口坐标为 -32000，存了会把窗口开到屏幕外

        Rect rect;
        if (IsZoomed(hwnd))
        {
            var wp = new WindowPlacement { length = Marshal.SizeOf<WindowPlacement>() };
            if (!GetWindowPlacement(hwnd, ref wp)) return null;
            rect = wp.rcNormalPosition;
        }
        else
        {
            if (!GetWindowRect(hwnd, out rect)) return null;
        }

        int w = rect.Right - rect.Left;
        int h = rect.Bottom - rect.Top;
        if (w <= 0 || h <= 0) return null;

        try
        {
            IntPtr monitor = MonitorFromRect(ref rect, MonitorDefaultToNearest);
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfoW(monitor, ref info) &&
                Sanitize(new WindowBounds(rect.Left, rect.Top, w, h),
                    info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom) is { } safe)
                return safe;
            return new WindowBounds(rect.Left, rect.Top, w, h);
        }
        catch
        {
            return null;
        }
    }

    public static void Write(WindowBounds bounds)
    {
        try
        {
            string? dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(FilePath, $"{bounds.X},{bounds.Y},{bounds.Width},{bounds.Height}");
        }
        catch
        {
            // 保存失败不影响运行
        }
    }

    public static void Save(IntPtr hwnd)
    {
        if (TryCapture(hwnd) is { } bounds) Write(bounds);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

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

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref Rect rect, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
}
