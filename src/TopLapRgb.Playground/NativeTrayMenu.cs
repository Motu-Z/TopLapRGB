using System.Runtime.InteropServices;

namespace TopLapRgb.Playground;

/// <summary>原生托盘菜单：沿用 Zentwik 的 uxtheme 明暗入口，菜单在弹出前定好主题。</summary>
internal static class NativeTrayMenu
{
    private const int Windows11Build = 22000;
    private const int ForceDark = 2;
    private const int ForceLight = 3;

    private const uint MF_STRING = 0x0000;
    private const uint MF_POPUP = 0x0010;
    private const uint MF_CHECKED = 0x0008;
    private const uint TPM_LEFTALIGN = 0x0000;
    private const uint TPM_BOTTOMALIGN = 0x0040;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;

    private static bool? _appliedDark;

    public static int Show(IntPtr owner, bool darkTaskbar, int activeTier, bool lightingOn)
    {
        ApplyTheme(darkTaskbar);
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return 0;

        try
        {
            AppendMenuW(menu, MF_STRING, (IntPtr)1, "打开控制台");

            IntPtr brightness = CreatePopupMenu();
            if (brightness != IntPtr.Zero)
            {
                int[] percents = [25, 50, 75, 100];
                for (int i = 0; i < percents.Length; i++)
                {
                    AppendMenuW(brightness, MF_STRING | (i == activeTier ? MF_CHECKED : 0),
                        (IntPtr)(10 + i), percents[i] + "%");
                }
                AppendMenuW(menu, MF_POPUP, brightness, "亮度");
            }

            AppendMenuW(menu, MF_STRING, (IntPtr)3, lightingOn ? "关闭灯效" : "开启灯效");
            AppendMenuW(menu, MF_STRING, (IntPtr)4, "退出");
            SetMenuDefaultItem(menu, 1, 0);

            GetCursorPos(out POINT point);
            SetForegroundWindow(owner);
            int command = TrackPopupMenuEx(
                menu,
                TPM_LEFTALIGN | TPM_BOTTOMALIGN | TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY,
                point.X, point.Y, owner, IntPtr.Zero);
            PostMessageW(owner, 0, IntPtr.Zero, IntPtr.Zero);
            return command;
        }
        finally
        {
            // 子菜单随父菜单一起释放。
            DestroyMenu(menu);
        }
    }

    private static void ApplyTheme(bool dark)
    {
        if (_appliedDark == dark) return;
        try
        {
            if (Environment.OSVersion.Version.Build < Windows11Build) return;
            SetPreferredAppMode(dark ? ForceDark : ForceLight);
            FlushMenuThemes();
            _appliedDark = dark;
        }
        catch (EntryPointNotFoundException)
        {
            // 精简版系统缺导出：沿用系统默认菜单颜色。
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int mode);

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, IntPtr uIDNewItem, string item);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int TrackPopupMenuEx(IntPtr hMenu, uint flags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint item, uint byPosition);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
