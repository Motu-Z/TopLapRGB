using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Playground;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\TopLapRgb.Playground.SingleInstance";
    private const int SwHide = 0;

    [STAThread]
    private static int Main(string[] args)
    {
        // 采集模式不持有运行实例锁、不挂载硬件，可与托盘实例或 MRT 并存。
        if (args.Contains("--watch-acpi"))
        {
            if (!args.Contains("--console"))
            {
                Console.Error.WriteLine("--watch-acpi 需要同时指定 --console 才能在控制台查看事件码");
                return 2;
            }
            return RunWatchAcpi();
        }

        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew) return 0;

        try
        {
            return Run(args);
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch { }
        }
    }

    private static int RunWatchAcpi()
    {
        using var exit = new ManualResetEventSlim(false);
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            exit.Set();
        };
        var source = new WmiAcpiKeyEventSource(msg => Console.WriteLine("[ACPI 监听] " + msg));
        try
        {
            using var raw = source.SubscribeRaw(code => Console.WriteLine($"[ACPI] code={code}"));
            source.Start();
            Console.WriteLine("ACPI 事件监听中（仅打印事件码，不写灯效、不改配置），按 Ctrl+C 退出");
            exit.Wait();
        }
        finally
        {
            source.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        return 0;
    }

    private static int Run(string[] args)
    {
        bool consoleMode = args.Contains("--console");
        if (!consoleMode) HideOwnedConsoleWindow();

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
            probe = TongfangProbe.Probe(ec: new AcpiDriverEcReader(), log: FirmwareLog);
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

        string statePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TopLapRgb",
            "toplaprgb-state.json");
        var loaded = HotkeyConfigJson.ReadStateDocument(statePath, msg => Console.WriteLine("[状态] " + msg));
        var state = loaded.State;
        var hotkeys = loaded.Hotkeys;
        state.PowerEnv = powerMonitor.Current;

        if (!rawInput.Start()) Console.Error.WriteLine($"RawInput 不可用：{rawInput.LastError}");
        if (audioSource == null) Console.Error.WriteLine($"音频频谱不可用：{audioError}");
        if (screenSource == null) Console.Error.WriteLine($"屏幕采样不可用：{screenError}");
        if (keyboard != null)
            Console.WriteLine($"硬件已挂载：{probe!.Detail}");
        else if (!string.IsNullOrEmpty(deviceMessage))
            Console.WriteLine($"硬件未挂载（虚拟画布模式）：{deviceMessage}");

        var saveGate = new SemaphoreSlim(1, 1);
        async Task PersistStateAsync(LightingState snapshot, CancellationToken token)
        {
            await saveGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                string? dir = Path.GetDirectoryName(statePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = HotkeyConfigJson.SerializeStateDocument(layout.Id, snapshot, hotkeys);
                string temp = statePath + ".tmp";
                await File.WriteAllTextAsync(temp, json, token).ConfigureAwait(false);
                File.Move(temp, statePath, overwrite: true);
            }
            finally
            {
                saveGate.Release();
            }
        }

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
                saveGate.Wait();
                try
                {
                    HotkeyConfigJson.WriteHotkeysToStateFile(statePath, hk, msg => Console.WriteLine("[热键] " + msg));
                }
                finally
                {
                    saveGate.Release();
                }
            },
            LeaseWarning = leaseWarning,
            Log = msg => Console.WriteLine(msg),
            StatePersistAsync = PersistStateAsync,
            HardwareRecoverer = failed =>
            {
                // 已持有单写者租约，直接重探测；新实例接管后由运行时释放旧实例。
                var recoveredProbe = TongfangProbe.Probe(ec: new AcpiDriverEcReader(), log: FirmwareLog);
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

        object shutdownLock = new();
        Task? shutdownTask = null;
        Task ShutdownAsync()
        {
            lock (shutdownLock)
            {
                shutdownTask ??= CleanupAsync();
                return shutdownTask;
            }
        }
        async Task CleanupAsync()
        {
            try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
            HandBackNow();
            await server.StopAsync().ConfigureAwait(false);
            keyboard?.Dispose();
            probe?.Dispose();
            deviceLease?.Dispose();
            audioSource?.Dispose();
            screenSource?.Dispose();
        }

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

        try
        {
            server.StartAsync().GetAwaiter().GetResult();
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            Console.WriteLine($"TopLapRGB Playground: {server.Url}");
            if (consoleMode)
            {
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
                exit.Task.GetAwaiter().GetResult();
            }
            else
            {
                using var tray = new TrayApplicationContext(server, server.Url, keyboard != null, deviceMessage, leaseWarning, ShutdownAsync);
                Application.Run(tray);
            }
        }
        finally
        {
            ShutdownAsync().GetAwaiter().GetResult();
        }
        return 0;
    }

    private static void FirmwareLog(string message) => Console.WriteLine("[固件] " + message);

    private static void HideOwnedConsoleWindow()
    {
        IntPtr window = GetConsoleWindow();
        if (window == IntPtr.Zero) return;
        // 仅隐藏本进程独占的控制台（双击启动）；从已有终端启动时保留窗口。
        uint[] processes = new uint[2];
        if (GetConsoleProcessList(processes, (uint)processes.Length) != 1) return;
        ShowWindow(window, SwHide);
    }

    private static string FindLayoutFile(string[] args)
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

    private static string? FindLayoutByName(string name)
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

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList([Out] uint[] processList, uint processCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
