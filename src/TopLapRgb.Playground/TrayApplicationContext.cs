using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;
using TopLapRgb.Core;
using TopLapRgb.Host;

namespace TopLapRgb.Playground;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private const int TooltipMaxLength = 63;
    private const string TrayIconResourceName = "TopLapRgb.Playground.Assets.TopLapRGB.ico";
    private const string TrayDarkResourceName = "TopLapRgb.Playground.Assets.tray-on-dark.bin";
    private const string TrayLightResourceName = "TopLapRgb.Playground.Assets.tray-on-light.bin";
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private readonly TopLapRgbServer _server;
    private readonly string _consoleUrl;
    private readonly bool _hardwareAttached;
    private readonly string? _deviceMessage;
    private readonly string _leaseWarning;
    private readonly Func<Task> _shutdownAsync;
    private readonly NotifyIcon _notifyIcon;
    private readonly TrayIconSet _onDark = TrayIconSet.Load(TrayDarkResourceName);
    private readonly TrayIconSet _onLight = TrayIconSet.Load(TrayLightResourceName);
    private readonly Icon? _fallbackIcon;
    private readonly ThemeChangeWindow _themeWindow;
    private Icon? _currentIcon;
    private bool _darkTaskbar;
    private int _iconSize;

    public TrayApplicationContext(
        TopLapRgbServer server,
        string consoleUrl,
        bool hardwareAttached,
        string? deviceMessage,
        string leaseWarning,
        Func<Task> shutdownAsync)
    {
        _server = server;
        _consoleUrl = consoleUrl;
        _hardwareAttached = hardwareAttached;
        _deviceMessage = deviceMessage;
        _leaseWarning = leaseWarning ?? "";
        _shutdownAsync = shutdownAsync;

        _fallbackIcon = LoadTrayIcon();
        _darkTaskbar = !IsTaskbarLight();
        _iconSize = SystemInformation.SmallIconSize.Width;
        _currentIcon = SelectTrayIcon();
        _notifyIcon = new NotifyIcon
        {
            Icon = _currentIcon ?? SystemIcons.Application,
            Visible = true,
        };
        _notifyIcon.MouseClick += OnTrayMouseClick;
        _themeWindow = new ThemeChangeWindow(OnEnvironmentChanged);
        Log("托盘图标：" + (_darkTaskbar ? "深色" : "浅色") + "任务栏 " + _iconSize + "px");
        RefreshStatus();
    }

    private static Icon? LoadTrayIcon()
    {
        // 兜底图标同样来自嵌入资源，运行时不依赖外部文件。
        using var stream = typeof(TrayApplicationContext).Assembly.GetManifestResourceStream(TrayIconResourceName);
        if (stream == null) return null;
        return new Icon(stream, SystemInformation.SmallIconSize);
    }

    private Icon? SelectTrayIcon() =>
        (_darkTaskbar ? _onDark : _onLight).CreateIcon(_iconSize) ?? _fallbackIcon;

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

    private void OnEnvironmentChanged()
    {
        bool dark = !IsTaskbarLight();
        int size = Math.Clamp(SystemInformation.SmallIconSize.Width, 16, 48);
        if (dark == _darkTaskbar && size == _iconSize) return;

        Icon? next = (dark ? _onDark : _onLight).CreateIcon(size) ?? _fallbackIcon;
        if (next == null) return;

        Icon? previous = _currentIcon;
        _currentIcon = next;
        _darkTaskbar = dark;
        _iconSize = size;
        _notifyIcon.Icon = next;
        if (previous != null && previous != _fallbackIcon) previous.Dispose();
        Log("托盘图标切换：" + (dark ? "深色" : "浅色") + "任务栏 " + size + "px");
        RefreshStatus();
    }

    private void OnTrayMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            RunUi(OpenConsole);
            return;
        }
        if (e.Button != MouseButtons.Right) return;
        try
        {
            _darkTaskbar = !IsTaskbarLight();
            var state = _server.Runtime.GetStateSnapshot();
            int activeTier = NearestBrightnessTier(state.Brightness);
            int command = NativeTrayMenu.Show(_themeWindow.Handle, _darkTaskbar, activeTier, state.RunMode);
            switch (command)
            {
                case NativeTrayMenu.CommandOpenConsole:
                    RunUi(OpenConsole);
                    break;
                case NativeTrayMenu.CommandModeSoftware:
                    RunUi(() => SetRunMode(RunMode.ActiveSoftware));
                    break;
                case NativeTrayMenu.CommandModeFirmware:
                    RunUi(() => SetRunMode(RunMode.FirmwareNative));
                    break;
                case NativeTrayMenu.CommandModeIdle:
                    RunUi(() => SetRunMode(RunMode.Idle));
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
            Log("托盘菜单失败：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _themeWindow.Destroy();
            try { _notifyIcon.Visible = false; } catch { }
            _notifyIcon.MouseClick -= OnTrayMouseClick;
            _notifyIcon.Dispose();
            if (_currentIcon != null && _currentIcon != _fallbackIcon) _currentIcon.Dispose();
            _fallbackIcon?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void RefreshStatus() =>
        _notifyIcon.Text = Truncate("TopLapRGB - " + BuildStatusText(), TooltipMaxLength);

    private string BuildStatusText()
    {
        var runtime = _server.Runtime;
        if (runtime.HardwareFaulted) return "硬件故障";
        if (runtime.HardwareAttached || _hardwareAttached) return "硬件已挂载";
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

    private void OpenConsole() =>
        Process.Start(new ProcessStartInfo(_consoleUrl) { UseShellExecute = true });

    private void SetBrightness(int percent)
    {
        var state = _server.Runtime.GetStateSnapshot();
        state.Brightness = percent / 100.0;
        _server.ApplyState(state);
        RefreshStatus();
    }

    private void SetRunMode(RunMode mode)
    {
        var state = _server.Runtime.GetStateSnapshot();
        if (state.RunMode == mode) return;
        state.RunMode = mode;
        _server.ApplyState(state);
        RefreshStatus();
    }

    private async Task OnExitClick()
    {
        var ui = SynchronizationContext.Current;
        try
        {
            await _shutdownAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log("退出清理失败：" + ex.GetType().Name + " " + ex.Message);
        }
        if (ui != null) ui.Post(_ => ExitTray(), null);
        else ExitTray();
    }

    private void ExitTray()
    {
        try { _notifyIcon.Visible = false; } catch { }
        ExitThread();
    }

    private void RunUi(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log("托盘操作失败：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";

    private static void Log(string message) => Console.Error.WriteLine("[托盘] " + message);

    /// <summary>隐藏窗口接收系统设置/显示变更消息，按消息刷新托盘图标（不定时轮询）。</summary>
    private sealed class ThemeChangeWindow : NativeWindow
    {
        private const int WmSettingChange = 0x001A;
        private const int WmDisplayChange = 0x007E;
        private const int WmThemeChanged = 0x031A;
        private readonly Action _onChange;

        public ThemeChangeWindow(Action onChange)
        {
            _onChange = onChange;
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg is WmSettingChange or WmDisplayChange or WmThemeChanged) _onChange();
        }

        public void Destroy() => DestroyHandle();
    }
}
