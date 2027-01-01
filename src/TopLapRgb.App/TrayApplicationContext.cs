using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TopLapRgb.Core;
using TopLapRgb.Host;

namespace TopLapRgb.App;

internal sealed class TrayApplicationContext : IDisposable
{
    private const int TooltipMaxLength = 63;
    private const uint TrayIconId = 1;
    private const string TrayIconResourceName = "TopLapRgb.App.Assets.TopLapRGB.ico";
    private const string TrayDarkResourceName = "TopLapRgb.App.Assets.tray-on-dark.bin";
    private const string TrayLightResourceName = "TopLapRgb.App.Assets.tray-on-light.bin";
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private const uint WmDestroy = 0x0002;
    private const uint WmQueryEndSession = 0x0011;
    private const uint WmEndSession = 0x0016;
    private const uint WmTimer = 0x0113;
    private const uint WmSettingChange = 0x001A;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmDpiChanged = 0x02E0;
    private const uint WmThemeChanged = 0x031A;
    private const uint WmTrayIcon = 0x8000 + 1;
    private const uint WmExitTray = 0x8000 + 2;
    private const uint WmActivate = 0x8000 + 3;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const int SmCxSmIcon = 49;
    private const uint ConsolePlacementTimerId = 1;
    private const uint ConsolePlacementPollMs = 500;
    private static readonly IntPtr IdiApplication = new(32512);
    private static int _classSequence;

    private readonly TopLapRgbServer _server;
    private readonly string _consoleUrl;
    private readonly string? _deviceMessage;
    private readonly string _leaseWarning;
    private readonly Func<Task> _shutdownAsync;
    private readonly TrayIconSet _onDark = TrayIconSet.Load(TrayDarkResourceName);
    private readonly TrayIconSet _onLight = TrayIconSet.Load(TrayLightResourceName);
    private readonly uint _wmTaskbarCreated;
    private readonly WndProc _wndProc;
    private readonly IntPtr _hInstance;
    private readonly string _className;

    private IntPtr _hwnd;
    private bool _classRegistered;
    private IntPtr _fallbackIcon;
    private bool _ownsFallbackIcon;
    private IntPtr _currentIcon;
    private bool _darkTaskbar;
    private int _iconSize;
    private bool _disposed;
    private WindowPlacementState? _lastRecordedPlacement;

    /// <summary>系统关机/注销会话结束前回调（WM_QUERYENDSESSION 阶段触发，窗口有限时间内应完成熄灯）。</summary>
    public Action? SessionEndingRequested { get; set; }

    public TrayApplicationContext(
        TopLapRgbServer server,
        string consoleUrl,
        string? deviceMessage,
        string leaseWarning,
        Func<Task> shutdownAsync)
    {
        _server = server;
        _consoleUrl = consoleUrl;
        _deviceMessage = deviceMessage;
        _leaseWarning = leaseWarning ?? "";
        _shutdownAsync = shutdownAsync;
        _wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        _hInstance = GetModuleHandleW(null);
        _className = "TopLapRgbTray_" + Environment.ProcessId + "_" + Interlocked.Increment(ref _classSequence);
        _wndProc = WindowProc;

        var wc = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _hInstance,
            lpszClassName = _className,
        };
        if (RegisterClassExW(ref wc) == 0)
            throw new InvalidOperationException("RegisterClassExW 失败 Win32 " + Marshal.GetLastWin32Error());
        _classRegistered = true;

        // 必须使用隐藏顶级窗口（而非 HWND_MESSAGE），否则收不到 WM_SETTINGCHANGE 与 TaskbarCreated。
        _hwnd = CreateWindowExW(0, _className, "TopLapRGB.Tray", 0, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, _hInstance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            UnregisterClassW(_className, _hInstance);
            _classRegistered = false;
            throw new InvalidOperationException("CreateWindowExW 失败 Win32 " + err);
        }

        _darkTaskbar = !IsTaskbarLight();
        _iconSize = GetSmallIconSize(_hwnd);
        _fallbackIcon = LoadFallbackIcon(_iconSize, out _ownsFallbackIcon);
        _currentIcon = SelectTrayIcon(_darkTaskbar, _iconSize);
        AddTrayIcon();
        _lastRecordedPlacement = _server.Runtime.GetGlobalStateSnapshot().Window;
        SetTimer(_hwnd, ConsolePlacementTimerId, ConsolePlacementPollMs, IntPtr.Zero);
        Log("托盘图标：" + (_darkTaskbar ? "深色" : "浅色") + "任务栏 " + _iconSize + "px");
        RefreshStatus();
    }

    private static IntPtr LoadFallbackIcon(int size, out bool ownsHandle)
    {
        // 兜底图标同样来自嵌入资源，运行时不依赖外部文件。
        using var stream = typeof(TrayApplicationContext).Assembly.GetManifestResourceStream(TrayIconResourceName);
        if (stream != null)
        {
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            IntPtr icon = TrayIconSet.CreateIconFromIcoBytes(ms.ToArray(), size);
            if (icon != IntPtr.Zero)
            {
                ownsHandle = true;
                return icon;
            }
        }
        ownsHandle = false;
        return LoadIconW(IntPtr.Zero, IdiApplication);
    }

    private IntPtr SelectTrayIcon(bool dark, int size)
    {
        IntPtr icon = (dark ? _onDark : _onLight).CreateIcon(size);
        return icon != IntPtr.Zero ? icon : _fallbackIcon;
    }

    private static int GetSmallIconSize(IntPtr hwnd)
    {
        try
        {
            uint dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : 0;
            if (dpi == 0) dpi = GetDpiForSystem();
            if (dpi > 0) return Math.Clamp(GetSystemMetricsForDpi(SmCxSmIcon, dpi), 16, 48);
        }
        catch (EntryPointNotFoundException)
        {
            // 旧版系统缺少 DPI API 时回退到标准 GetSystemMetrics。
        }
        return Math.Clamp(GetSystemMetrics(SmCxSmIcon), 16, 48);
    }

    private static bool IsTaskbarLight()
    {
        // 任务栏深浅与系统主题分别存储；任务栏键缺失时回退到应用主题。
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            if (key?.GetValue("SystemUsesLightTheme") is int taskbar) return taskbar != 0;
            if (key?.GetValue("AppsUseLightTheme") is int app) return app != 0;
        }
        catch
        {
            // 注册表不可读时按深色任务栏处理。
        }
        return false;
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmTrayIcon)
        {
            uint mouseMsg = (uint)((long)lParam & 0xFFFF);
            if (mouseMsg == WmLButtonUp)
            {
                RunUi(OpenConsole);
                return IntPtr.Zero;
            }
            if (mouseMsg == WmRButtonUp)
            {
                ShowTrayMenu();
                return IntPtr.Zero;
            }
        }
        else if (_wmTaskbarCreated != 0 && msg == _wmTaskbarCreated)
        {
            AddTrayIcon();
            Log("检测到资源管理器重启，已重新注册托盘图标");
            return IntPtr.Zero;
        }
        else if (msg is WmSettingChange or WmDisplayChange or WmThemeChanged or WmDpiChanged)
        {
            OnEnvironmentChanged();
        }
        else if (msg == WmTimer && wParam == (IntPtr)ConsolePlacementTimerId)
        {
            TrackConsoleWindow();
            return IntPtr.Zero;
        }
        else if (msg == WmActivate)
        {
            RunUi(OpenConsole);
            return IntPtr.Zero;
        }
        else if (msg == WmQueryEndSession)
        {
            try { SessionEndingRequested?.Invoke(); }
            catch (Exception ex) { Log("会话结束熄灯异常：" + ex.Message); }
            return new IntPtr(1);
        }
        else if (msg == WmEndSession)
        {
            try { SessionEndingRequested?.Invoke(); }
            catch (Exception ex) { Log("会话结束熄灯异常：" + ex.Message); }
            return IntPtr.Zero;
        }
        else if (msg == WmExitTray)
        {
            ExitTray();
            return IntPtr.Zero;
        }
        else if (msg == WmDestroy)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void AddTrayIcon()
    {
        if (_hwnd == IntPtr.Zero) return;
        var nid = CreateNotifyIconData();
        nid.uFlags = NifMessage | NifIcon | NifTip;
        nid.hIcon = _currentIcon;
        nid.szTip = BuildTooltip();
        Shell_NotifyIconW(NimAdd, ref nid);
    }

    private void RemoveTrayIcon()
    {
        if (_hwnd == IntPtr.Zero) return;
        var nid = CreateNotifyIconData();
        Shell_NotifyIconW(NimDelete, ref nid);
    }

    private NotifyIconData CreateNotifyIconData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _hwnd,
        uID = TrayIconId,
        uCallbackMessage = WmTrayIcon,
        szTip = "",
    };

    private void OnEnvironmentChanged()
    {
        bool dark = !IsTaskbarLight();
        int size = GetSmallIconSize(_hwnd);
        if (dark == _darkTaskbar && size == _iconSize) return;

        IntPtr next = SelectTrayIcon(dark, size);
        if (next == IntPtr.Zero) return;

        IntPtr previous = _currentIcon;
        _currentIcon = next;
        _darkTaskbar = dark;
        _iconSize = size;

        var nid = CreateNotifyIconData();
        nid.uFlags = NifIcon | NifTip;
        nid.hIcon = _currentIcon;
        nid.szTip = BuildTooltip();
        Shell_NotifyIconW(NimModify, ref nid);

        if (previous != IntPtr.Zero && previous != _fallbackIcon)
            TrayIconSet.DestroyIconSafe(previous);
        Log("托盘图标切换：" + (dark ? "深色" : "浅色") + "任务栏 " + size + "px");
    }

    private void ShowTrayMenu()
    {
        try
        {
            IntPtr hwnd = _hwnd;
            bool darkTaskbar = !IsTaskbarLight();
            var global = _server.Runtime.GetGlobalStateSnapshot();
            int activeTier = NearestBrightnessTier(global.MasterBrightness / 100.0);
            var views = _server.Runtime.GetDeviceViews();
            var primary = views.FirstOrDefault(v => string.Equals(v.DeviceKey, global.PrimaryDeviceKey, StringComparison.Ordinal) && v.Capabilities.FormFactor == DeviceFormFactor.Keyboard)
                ?? views.FirstOrDefault(v => v.Capabilities.FormFactor == DeviceFormFactor.Keyboard);
            bool paused = global.Lifecycle == AppLifecycle.Idle;
            bool firmwareCapable = primary != null
                && primary.Capabilities.FormFactor == DeviceFormFactor.Keyboard
                && primary.Capabilities.NativeEffects is not { Count: > 0 }
                && (primary.Firmware.State.Supported || primary.Capabilities.SupportsFirmwareRead);
            int command = NativeTrayMenu.Show(hwnd, darkTaskbar, activeTier, paused, primary?.State.ControlSource, firmwareCapable);
            switch (command)
            {
                case NativeTrayMenu.CommandOpenConsole:
                    RunUi(OpenConsole);
                    break;
                case NativeTrayMenu.CommandModeSoftware:
                    RunUi(() => SetPrimaryControlSource(DeviceControlSource.Software));
                    break;
                case NativeTrayMenu.CommandModeFirmware:
                    RunUi(() => SetPrimaryControlSource(DeviceControlSource.Firmware));
                    break;
                case NativeTrayMenu.CommandLifecycleActive:
                    RunUi(() => SetLifecycle(AppLifecycle.Active));
                    break;
                case NativeTrayMenu.CommandLifecyclePaused:
                    RunUi(() => SetLifecycle(AppLifecycle.Idle));
                    break;
                case NativeTrayMenu.CommandExit:
                    _ = OnExitClick();
                    break;
                default:
                    if (command >= NativeTrayMenu.CommandBrightnessBase
                        && command < NativeTrayMenu.CommandBrightnessBase + NativeTrayMenu.BrightnessPercents.Length)
                    {
                        int percent = NativeTrayMenu.BrightnessPercents[command - NativeTrayMenu.CommandBrightnessBase];
                        RunUi(() => SetBrightness(percent));
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Log("托盘菜单失败：" + ex.GetType().Name + " " + ex.Message, LogSeverity.Error);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { RemoveTrayIcon(); } catch { }
        if (_hwnd != IntPtr.Zero)
        {
            KillTimer(_hwnd, ConsolePlacementTimerId);
            try { SaveConsolePlacement(); } catch { }
        }
        if (_currentIcon != IntPtr.Zero && _currentIcon != _fallbackIcon)
        {
            TrayIconSet.DestroyIconSafe(_currentIcon);
            _currentIcon = IntPtr.Zero;
        }
        if (_ownsFallbackIcon && _fallbackIcon != IntPtr.Zero)
        {
            TrayIconSet.DestroyIconSafe(_fallbackIcon);
            _fallbackIcon = IntPtr.Zero;
        }
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        if (_classRegistered)
        {
            UnregisterClassW(_className, _hInstance);
            _classRegistered = false;
        }
        GC.KeepAlive(_wndProc);
    }

    private void RefreshStatus()
    {
        if (_hwnd == IntPtr.Zero) return;
        var nid = CreateNotifyIconData();
        nid.uFlags = NifTip;
        nid.szTip = BuildTooltip();
        Shell_NotifyIconW(NimModify, ref nid);
    }

    private string BuildTooltip() => Truncate("TopLapRGB - " + BuildStatusText(), TooltipMaxLength);

    private string BuildStatusText()
    {
        var runtime = _server.Runtime;
        if (runtime.HardwareFaulted) return "硬件故障";
        if (runtime.HardwareAttached) return "硬件已挂载";
        string detail = !string.IsNullOrWhiteSpace(_leaseWarning) ? _leaseWarning : _deviceMessage ?? "";
        return string.IsNullOrWhiteSpace(detail) ? "虚拟画布模式" : "虚拟画布模式：" + detail;
    }

    private static int NearestBrightnessTier(double brightness)
    {
        int best = 0;
        double minDelta = double.MaxValue;
        for (int i = 0; i < NativeTrayMenu.BrightnessPercents.Length; i++)
        {
            double delta = Math.Abs(brightness - NativeTrayMenu.BrightnessPercents[i] / 100.0);
            if (delta < minDelta)
            {
                minDelta = delta;
                best = i;
            }
        }
        return best;
    }

    public void RequestActivate()
    {
        IntPtr hwnd = _hwnd;
        if (hwnd != IntPtr.Zero) PostMessageW(hwnd, WmActivate, IntPtr.Zero, IntPtr.Zero);
    }

    private void OpenConsole()
    {
        if (ConsoleBrowserLauncher.TryActivateExisting(ConsoleBrowserLauncher.ConsoleWindowTitle)) return;
        var global = _server.Runtime.GetGlobalStateSnapshot();
        ConsoleBrowserLauncher.Open(_consoleUrl, global.OpenInAppWindow, global.Window);
    }

    // 周期采样浏览器控制台窗口：钳制最小尺寸并记录位置；最小化窗口由 Capture 直接跳过。
    private void TrackConsoleWindow()
    {
        try
        {
            if (ConsoleBrowserLauncher.IsRestoringWindow) return;
            IntPtr hwnd = ConsoleBrowserLauncher.TryFindConsoleWindow(ConsoleBrowserLauncher.ConsoleWindowTitle);
            if (hwnd == IntPtr.Zero) return;
            WindowPlacementStore.EnforceMinimum(hwnd);
            if (WindowPlacementStore.Capture(hwnd) is not { } placement) return;
            RecordPlacement(placement);
        }
        catch (Exception ex)
        {
            Log("保存窗口位置失败：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private void SaveConsolePlacement()
    {
        if (ConsoleBrowserLauncher.CapturePlacement(ConsoleBrowserLauncher.ConsoleWindowTitle) is { } placement)
            RecordPlacement(placement);
    }

    private void RecordPlacement(WindowPlacementState placement)
    {
        if (SamePlacement(_lastRecordedPlacement, placement)) return;
        _lastRecordedPlacement = placement;
        _server.Runtime.RecordWindowPlacement(placement);
    }

    private static bool SamePlacement(WindowPlacementState? a, WindowPlacementState? b)
    {
        if (a == null || b == null) return a == null && b == null;
        return a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height && a.Maximized == b.Maximized;
    }

    private void SetBrightness(int percent)
    {
        var global = _server.Runtime.GetGlobalStateSnapshot();
        global.MasterBrightness = Math.Clamp(percent, 0, 100);
        _server.Runtime.ApplyGlobalState(global);
        RefreshStatus();
    }

    private void SetLifecycle(AppLifecycle lifecycle)
    {
        var global = _server.Runtime.GetGlobalStateSnapshot();
        if (global.Lifecycle == lifecycle) return;
        global.Lifecycle = lifecycle;
        _server.Runtime.ApplyGlobalState(global);
        RefreshStatus();
    }

    private void SetPrimaryControlSource(DeviceControlSource source)
    {
        var global = _server.Runtime.GetGlobalStateSnapshot();
        var views = _server.Runtime.GetDeviceViews();
        var target = views.FirstOrDefault(v => string.Equals(v.DeviceKey, global.PrimaryDeviceKey, StringComparison.Ordinal) && v.Capabilities.FormFactor == DeviceFormFactor.Keyboard)
            ?? views.FirstOrDefault(v => v.Capabilities.FormFactor == DeviceFormFactor.Keyboard);
        if (target == null) return;
        bool firmwareCapable = target.Capabilities.NativeEffects is not { Count: > 0 }
            && (target.Firmware.State.Supported || target.Capabilities.SupportsFirmwareRead);
        if (source == DeviceControlSource.Firmware && !firmwareCapable) return;
        if (global.Lifecycle != AppLifecycle.Active)
        {
            global = _server.Runtime.GetGlobalStateSnapshot();
            global.Lifecycle = AppLifecycle.Active;
            _server.Runtime.ApplyGlobalState(global);
        }
        var state = _server.Runtime.GetDeviceState(target.DeviceKey);
        if (state == null || state.ControlSource == source) { RefreshStatus(); return; }
        state.ControlSource = source;
        _server.Runtime.ApplyDeviceState(target.DeviceKey, state);
        RefreshStatus();
    }

    private async Task OnExitClick()
    {
        IntPtr hwnd = _hwnd;
        try { SaveConsolePlacement(); } catch { }
        try
        {
            await _shutdownAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log("退出清理失败：" + ex.GetType().Name + " " + ex.Message, LogSeverity.Error);
        }
        if (hwnd != IntPtr.Zero) PostMessageW(hwnd, WmExitTray, IntPtr.Zero, IntPtr.Zero);
    }

    private void ExitTray()
    {
        try { RemoveTrayIcon(); } catch { }
        PostQuitMessage(0);
    }

    private void RunUi(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log("托盘操作失败：" + ex.GetType().Name + " " + ex.Message, LogSeverity.Error);
        }
    }

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";

    private static void Log(string message, LogSeverity severity = LogSeverity.Info) => AppLog.Write(severity, "[托盘] " + message);

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassEx wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string className, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetTimer(IntPtr hWnd, uint idEvent, uint elapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(IntPtr hWnd, uint idEvent);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);
}
