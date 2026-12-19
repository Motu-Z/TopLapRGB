using System.Diagnostics;
using Microsoft.Win32;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;

var layout = KeyboardLayout.LoadFile(FindLayoutFile(args));

WasapiLoopbackAudioSource.TryCreate(out var audioSource, out string? audioError);
GdiScreenSampleSource.TryCreate(out var screenSource, out string? screenError, 9, 4);
var powerMonitor = new SystemPowerStatusMonitor();
var idleMonitor = new GlobalIdleMonitor();
using var rawInput = new RawInputKeyboard(layout);

TongfangDeviceLease? deviceLease = null;
TongfangProbeResult? probe = null;
TongfangKeyboard? keyboard = null;
TongfangOutputPipeline? pipeline = null;
string? deviceMessage = null;
string leaseWarning = "";
if (TongfangDeviceLease.TryAcquire("TopLapRgb.Tongfang.Keyboard", TimeSpan.FromMilliseconds(200), out deviceLease, out string leaseMessage))
{
    // 已取得单写者租约：先按标记做一次强杀自愈，再探测/挂载硬件。
    TongfangModeMarker.TrySelfHeal(msg => Console.WriteLine("[自愈] " + msg));
    probe = TongfangProbe.Probe(ec: new AcpiDriverEcReader());
    if (probe.Keyboard != null)
    {
        keyboard = probe.Keyboard;
        pipeline = new TongfangOutputPipeline(layout, probe.LedCapability, keyboard);
    }
    else if (probe != null)
    {
        deviceMessage = probe.Detail + (probe.Failure != null ? "：" + probe.Failure : "");
        probe.Dispose();
        probe = null;
        deviceLease?.Dispose();
        deviceLease = null;
    }
}
else
{
    deviceMessage = leaseMessage;
    leaseWarning = leaseMessage;
}

var state = DefaultState.Create();
state.PowerEnv = powerMonitor.Current;
string hotkeyStatePath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "TopLapRgb",
    "toplaprgb-state.json");
var hotkeys = HotkeyConfigJson.ReadFromStateFile(hotkeyStatePath, msg => Console.WriteLine("[热键] " + msg));

if (!rawInput.Start()) Console.Error.WriteLine($"RawInput 不可用：{rawInput.LastError}");
if (audioSource == null) Console.Error.WriteLine($"音频频谱不可用：{audioError}");
if (screenSource == null) Console.Error.WriteLine($"屏幕采样不可用：{screenError}");
if (keyboard != null)
    Console.WriteLine($"硬件已挂载：{probe!.Detail}");
else if (!string.IsNullOrEmpty(deviceMessage))
    Console.WriteLine($"硬件未挂载（虚拟画布模式）：{deviceMessage}");

var server = new TopLapRgbServer(new TopLapRgbServerOptions
{
    Layout = layout,
    State = state,
    Firmware = keyboard != null ? (IFirmwareController)keyboard : NullFirmwareController.Instance,
    Keyboard = keyboard,
    Pipeline = pipeline,
    Audio = audioSource,
    Screen = screenSource,
    Power = powerMonitor,
    Idle = idleMonitor,
    RawInput = rawInput,
    Hotkeys = hotkeys,
    HotkeysChanged = hk =>
    {
        hotkeys = hk;
        HotkeyConfigJson.WriteHotkeysToStateFile(hotkeyStatePath, hk, msg => Console.WriteLine("[热键] " + msg));
    },
    LeaseWarning = leaseWarning,
    Log = msg => Console.WriteLine(msg),
    HardwareRecoverer = failed =>
    {
        // 已持有单写者租约，直接重探测；新实例接管后由运行时释放旧实例。
        var recoveredProbe = TongfangProbe.Probe(ec: new AcpiDriverEcReader());
        if (recoveredProbe.Keyboard is not { } recoveredKeyboard)
        {
            recoveredProbe.Dispose();
            return null;
        }
        probe = recoveredProbe;
        keyboard = recoveredKeyboard;
        pipeline = new TongfangOutputPipeline(layout, recoveredProbe.LedCapability, recoveredKeyboard);
        return new HardwareRecoveryResult(recoveredKeyboard, pipeline);
    },
});

var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
void HandBackNow()
{
    try
    {
        if (keyboard is { } kb && (kb.SoftwareStreaming || kb.Faulted))
        {
            if (!kb.HandBackToFirmware()) kb.HandBackBestEffort();
        }
    }
    catch
    {
    }
}
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    exit.TrySetResult();
};
AppDomain.CurrentDomain.ProcessExit += (_, _) =>
{
    HandBackNow();
    exit.TrySetResult();
};
AppDomain.CurrentDomain.UnhandledException += (_, _) => HandBackNow();

await server.StartAsync();
const int resumeRecoveryDelayMs = 1500;
void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
{
    if (e.Mode == PowerModes.Suspend)
    {
        try
        {
            server.SuspendOutput();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"休眠交还异常：{ex.Message}");
        }
        return;
    }
    if (e.Mode == PowerModes.Resume)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(resumeRecoveryDelayMs).ConfigureAwait(false);
            try
            {
                server.ResumeOutput();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"唤醒恢复异常：{ex.Message}");
            }
        });
    }
}
SystemEvents.PowerModeChanged += OnPowerModeChanged;
Console.WriteLine($"TopLapRGB Playground: {server.Url}");
if (!args.Contains("--no-browser"))
{
    try
    {
        Process.Start(new ProcessStartInfo(server.Url) { UseShellExecute = true });
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"无法自动打开浏览器: {ex.Message}");
    }
}

try
{
    await exit.Task;
}
finally
{
    try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
    await server.StopAsync();
    keyboard?.Dispose();
    probe?.Dispose();
    deviceLease?.Dispose();
    audioSource?.Dispose();
    screenSource?.Dispose();
}

static string FindLayoutFile(string[] args)
{
    string? requested = null;
    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] == "--layout" && i + 1 < args.Length)
        {
            requested = args[i + 1];
            break;
        }
        if (args[i].StartsWith("--layout=", StringComparison.Ordinal))
        {
            requested = args[i]["--layout=".Length..];
            break;
        }
    }
    if (!string.IsNullOrWhiteSpace(requested))
    {
        string name = requested.Trim();
        if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) name += ".json";
        string? requestedPath = FindLayoutByName(Path.GetFileName(name));
        if (requestedPath != null) return requestedPath;
        return FindLayoutByName("generic-ansi-102.json")
            ?? throw new FileNotFoundException("layouts/generic-ansi-102.json not found.");
    }
    return FindLayoutByName("tongfang-ansi-101.json")
        ?? FindLayoutByName("generic-ansi-102.json")
        ?? throw new FileNotFoundException("layouts/tongfang-ansi-101.json and layouts/generic-ansi-102.json not found.");
}

static string? FindLayoutByName(string name)
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null)
    {
        string candidate = Path.Combine(dir.FullName, "layouts", name);
        if (File.Exists(candidate)) return candidate;
        dir = dir.Parent;
    }
    return null;
}
