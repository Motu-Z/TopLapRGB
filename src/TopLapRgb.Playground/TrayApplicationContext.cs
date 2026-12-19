using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using TopLapRgb.Core;
using TopLapRgb.Host;

namespace TopLapRgb.Playground;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private const int TooltipMaxLength = 63;
    private static readonly int[] BrightnessPercents = [25, 50, 75, 100];

    private readonly TopLapRgbServer _server;
    private readonly string _consoleUrl;
    private readonly bool _hardwareAttached;
    private readonly string? _deviceMessage;
    private readonly string _leaseWarning;
    private readonly Func<Task> _shutdownAsync;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem[] _brightnessItems;
    private readonly ToolStripMenuItem _toggleItem;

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

        _menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("打开控制台");
        openItem.Click += (_, _) => RunUi(OpenConsole);

        var brightnessMenu = new ToolStripMenuItem("亮度");
        _brightnessItems = new ToolStripMenuItem[BrightnessPercents.Length];
        for (int i = 0; i < BrightnessPercents.Length; i++)
        {
            int percent = BrightnessPercents[i];
            var item = new ToolStripMenuItem($"{percent}%");
            item.Click += (_, _) => RunUi(() => SetBrightness(percent));
            _brightnessItems[i] = item;
            brightnessMenu.DropDownItems.Add(item);
        }

        _toggleItem = new ToolStripMenuItem("关闭灯效");
        _toggleItem.Click += (_, _) => RunUi(ToggleLighting);

        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += OnExitClick;

        _menu.Items.Add(openItem);
        _menu.Items.Add(brightnessMenu);
        _menu.Items.Add(_toggleItem);
        _menu.Items.Add(exitItem);
        _menu.Opening += (_, _) => RunUi(RefreshMenu);

        _notifyIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            ContextMenuStrip = _menu,
            Visible = true,
        };
        RefreshMenu();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _notifyIcon.Visible = false; } catch { }
            _notifyIcon.Dispose();
            _menu.Dispose();
        }
        base.Dispose(disposing);
    }

    private void RefreshMenu()
    {
        var state = _server.Runtime.GetStateSnapshot();
        int activeTier = NearestBrightnessTier(state.Brightness);
        for (int i = 0; i < _brightnessItems.Length; i++)
            _brightnessItems[i].Checked = i == activeTier;
        _toggleItem.Text = state.RunMode == RunMode.Idle ? "开启灯效" : "关闭灯效";
        _notifyIcon.Text = Truncate("TopLapRGB - " + BuildStatusText(), TooltipMaxLength);
    }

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
        if (brightness <= 0.001) return -1;
        int best = 0;
        double minDelta = double.MaxValue;
        for (int i = 0; i < BrightnessPercents.Length; i++)
        {
            double delta = Math.Abs(brightness - BrightnessPercents[i] / 100.0);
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
    }

    private void ToggleLighting()
    {
        var state = _server.Runtime.GetStateSnapshot();
        state.RunMode = state.RunMode == RunMode.Idle ? RunMode.ActiveSoftware : RunMode.Idle;
        _server.ApplyState(state);
    }

    private async void OnExitClick(object? sender, EventArgs e)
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
        else if (_menu.IsHandleCreated) _menu.BeginInvoke(new Action(ExitTray));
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
}
