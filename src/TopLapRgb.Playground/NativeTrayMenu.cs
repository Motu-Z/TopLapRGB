using System.Runtime.InteropServices;
using TopLapRgb.Core;

namespace TopLapRgb.Playground;

/// <summary>原生托盘菜单：沿用 Zentwik 的 uxtheme 明暗入口，菜单在弹出前定好主题。</summary>
internal static class NativeTrayMenu
{
    public const int CommandOpenConsole = 1;
    public const int CommandBrightnessBase = 10;
    public const int CommandModeSoftware = 20;
    public const int CommandModeFirmware = 21;
    public const int CommandModeIdle = 22;
    public const int CommandExit = 4;
    public static readonly int[] BrightnessPercents = [0, 25, 50, 75, 100];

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

    public static int Show(IntPtr owner, bool darkTaskbar, int activeBrightnessTier, RunMode currentMode)
    {
        ApplyTheme(darkTaskbar);
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return 0;

        try
        {
            AppendMenuW(menu, MF_STRING, (IntPtr)CommandOpenConsole, "打开控制台");

            IntPtr brightness = CreatePopupMenu();
            if (brightness != IntPtr.Zero)
            {
                for (int i = 0; i < BrightnessPercents.Length; i++)
                {
                    AppendMenuW(brightness, MF_STRING | (i == activeBrightnessTier ? MF_CHECKED : 0),
                        (IntPtr)(CommandBrightnessBase + i), BrightnessPercents[i] + "%");
                }
                AppendMenuW(menu, MF_POPUP, brightness, "全局亮度");
            }

            IntPtr modes = CreatePopupMenu();
            if (modes != IntPtr.Zero)
            {
                AppendModeItem(modes, CommandModeSoftware, "软件", currentMode == RunMode.ActiveSoftware);
                AppendModeItem(modes, CommandModeFirmware, "固件", currentMode == RunMode.FirmwareNative);
                AppendModeItem(modes, CommandModeIdle, "空闲", currentMode == RunMode.Idle);
                AppendMenuW(menu, MF_POPUP, modes, "运行模式");
            }

            AppendMenuW(menu, MF_STRING, (IntPtr)CommandExit, "退出");
            SetMenuDefaultItem(menu, (uint)CommandOpenConsole, 0);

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

    private static void AppendModeItem(IntPtr menu, int command, string label, bool current) =>
        AppendMenuW(menu, MF_STRING | (current ? MF_CHECKED : 0), (IntPtr)command, label);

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
