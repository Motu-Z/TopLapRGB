using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.App;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\TopLapRGB.SingleInstance";
    private const string ActivateEventName = @"Local\TopLapRGB.Activate";
    private const string ConsoleTitle = "TopLapRGB";
    private const int AsfwAny = -1;
    private const int AttachParentProcess = -1;
    private const uint StdOutputHandle = unchecked((uint)-11);
    private const uint StdErrorHandle = unchecked((uint)-12);
    private const uint FileTypeDisk = 1;
    private const uint FileTypePipe = 3;
    private const string LogFileName = "toplaprgb.log";
    private const long LogMaxBytes = 1024 * 1024;

    [STAThread]
    private static int Main(string[] args)
    {
        TryEnablePerMonitorV2DpiAwareness();
        bool consoleMode = args.Contains("--console");
        if (consoleMode || args.Contains("--watch-acpi"))
        {
            EnsureConsoleAttached();
        }
        else
        {
            RedirectLogToFile();
        }

        // 采集模式不持有运行实例锁、不挂载硬件，可与托盘实例或 MRT 并存。
        if (args.Contains("--watch-acpi"))
        {
            if (!consoleMode)
            {
                Console.Error.WriteLine("--watch-acpi 需要同时指定 --console 才能在控制台查看事件码");
                return 2;
            }
            return RunWatchAcpi();
        }

        using var activateEvent = TryCreateActivateEvent();
        using var mutex = TryCreateSingleInstanceMutex(out bool createdNew);
        if (!createdNew || mutex == null)
        {
            // 已有实例，或命名锁因权限打不开：先发激活信号，再尝试唤回已有窗口。
            AllowSetForegroundWindow(AsfwAny);
            try { activateEvent.Set(); } catch { }
            bool activated = ConsoleBrowserLauncher.TryActivateExisting(ConsoleTitle);
            if (activated) return 0;
            if (!createdNew) return 0;  // 确认已有实例，激活信号已发出，交由它处理，不重复启动
            // 命名锁打不开且找不到窗口：按独立实例继续，驱动层租约兜住硬件
        }

        try
        {
            return Run(args, activateEvent);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[启动失败] " + ex);
            return 1;
        }
        finally
        {
            if (mutex != null)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }

    private static EventWaitHandle TryCreateActivateEvent()
    {
        try { return new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName); }
        catch
        {
            // 命名事件因权限不可用时退化为本地事件：跨进程唤回改用窗口枚举兜底。
            return new EventWaitHandle(false, EventResetMode.AutoReset);
        }
    }

    private static Mutex? TryCreateSingleInstanceMutex(out bool createdNew)
    {
        createdNew = true;
        try { return new Mutex(initiallyOwned: true, SingleInstanceMutexName, out createdNew); }
        catch
        {
            // 权限差异导致命名锁打不开时按独立实例继续；驱动层租约会阻止抢占硬件。
            return null;
        }
    }

    private static void EnsureConsoleAttached()
    {
        // WinExe 不创建控制台：管道/文件重定向沿用原句柄，否则附加父控制台，失败再新建。
        bool outputRedirected = IsRedirected(StdOutputHandle);
        bool errorRedirected = IsRedirected(StdErrorHandle);
        if (outputRedirected && errorRedirected) return;
        if (GetConsoleWindow() == IntPtr.Zero && !AttachConsole(AttachParentProcess) && !AllocConsole()) return;
        if (!outputRedirected && OpenConsoleWriter(error: false) is { } output)
            Console.SetOut(output);
        if (!errorRedirected && OpenConsoleWriter(error: true) is { } error)
            Console.SetError(error);
    }

    private static bool IsRedirected(uint stdHandle)
    {
        IntPtr handle = GetStdHandle(stdHandle);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return false;
        uint type = GetFileType(handle);
        return type == FileTypeDisk || type == FileTypePipe;
    }

    private static StreamWriter? OpenConsoleWriter(bool error)
    {
        Stream stream = error ? Console.OpenStandardError() : Console.OpenStandardOutput();
        if (stream == Stream.Null)
        {
            // AttachConsole 不会刷新标准句柄，此时直接打开当前控制台输出设备。
            try { stream = new FileStream("CONOUT$", FileMode.Open, FileAccess.Write, FileShare.Write); }
            catch { return null; }
        }
        return new StreamWriter(stream, Console.OutputEncoding) { AutoFlush = true };
    }

    private static void RedirectLogToFile()
    {
        string logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TopLapRgb",
            LogFileName);
        var writer = new LogFileWriter(logPath, LogMaxBytes);
        Console.SetOut(writer);
        Console.SetError(writer);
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

    private static int Run(string[] args, EventWaitHandle activateEvent)
    {
        bool consoleMode = args.Contains("--console");

        IDeviceDriverEntry[] drivers = [new TongfangDriverEntry(FirmwareLog)];
        var layout = KeyboardLayout.LoadFile(FindLayoutFile(args, drivers));

        WasapiLoopbackAudioSource.TryCreate(out var audioSource, out string? audioError);
        IScreenSampleSource? screenSource = CreateScreenSampleSource(out string? screenError, 9, 4);
        var powerMonitor = new SystemPowerStatusMonitor();
        var idleMonitor = new GlobalIdleMonitor();
        using var rawInput = new RawInputKeyboard(layout);

        ILightingDevice? device = null;
        string? deviceMessage = null;
        string leaseWarning = "";
        foreach (var entry in drivers)
        {
            if (entry.TryOpen(layout, out var opened, out string detail))
            {
                device = opened;
                deviceMessage = detail;
                break;
            }
            if (!string.IsNullOrEmpty(detail)) deviceMessage = detail;
            if (entry.LeaseWarning is { } warning) leaseWarning = warning;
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
        if (device != null)
            Console.WriteLine($"硬件已挂载：{deviceMessage}");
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
            Firmware = device?.Firmware ?? NullFirmwareController.Instance,
            Device = device,
            InterfacePathFilter = path =>
            {
                foreach (var entry in drivers)
                    if (entry.InterfacePathFilter(path)) return true;
                return false;
            },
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
            PreferredPort = state.PreferredPort,
            LeaseWarning = leaseWarning,
            Log = msg => Console.WriteLine(msg),
            StatePersistAsync = PersistStateAsync,
            HardwareRecoverer = failed =>
            {
                // 已持有单写者租约，直接重探测；新实例接管后由运行时释放旧实例。
                foreach (var entry in drivers)
                {
                    if (!entry.TryOpen(layout, out var recovered, out _)) continue;
                    device = recovered;
                    return new HardwareRecoveryResult(recovered!);
                }
                return null;
            },
        });

        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void HandBackNow()
        {
            try
            {
                if (device is { } current && (current.SoftwareStreaming || current.Faulted))
                {
                    if (!current.HandBackToFirmware())
                        current.HandBackBestEffort();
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
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Console.Error.WriteLine("[未处理异常] " + e.ExceptionObject);
            HandBackNow();
        };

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
            device?.Dispose();
            foreach (var entry in drivers) (entry as IDisposable)?.Dispose();
            audioSource?.Dispose();
            (screenSource as IDisposable)?.Dispose();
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
            Console.WriteLine($"TopLapRGB: {server.Url}");
            if (!args.Contains("--no-browser")) OpenBrowser(server.Url, server.Runtime.GetStateSnapshot().OpenInAppWindow);
            TrayApplicationContext? trayContext = null;
            var activateThread = new Thread(() =>
            {
                try
                {
                    while (activateEvent.WaitOne())
                    {
                        TrayApplicationContext? ctx = Volatile.Read(ref trayContext);
                        if (ctx != null)
                        {
                            ctx.RequestActivate();
                            continue;
                        }
                        if (ConsoleBrowserLauncher.TryActivateExisting("TopLapRGB")) continue;
                        OpenBrowser(server.Url, server.Runtime.GetStateSnapshot().OpenInAppWindow);
                    }
                }
                catch (ObjectDisposedException)
                {
                }
            }) { IsBackground = true, Name = "TopLapRgb.Activate" };
            activateThread.Start();
            if (consoleMode)
            {
                exit.Task.GetAwaiter().GetResult();
            }
            else
            {
                using var tray = new TrayApplicationContext(server, server.Url, deviceMessage, leaseWarning, ShutdownAsync);
                Volatile.Write(ref trayContext, tray);
                try { RunMessageLoop(); }
                finally { Volatile.Write(ref trayContext, null); }
            }
        }
        finally
        {
            ShutdownAsync().GetAwaiter().GetResult();
        }
        return 0;
    }

    private static IScreenSampleSource? CreateScreenSampleSource(out string? error, int columns, int rows)
    {
        const int dxgiFirstFrameTimeoutMs = 1000;
        const int pollStepMs = 50;

        if (DxgiScreenSampleSource.TryCreate(out var dxgi, out string? dxgiError, columns, rows, Console.WriteLine) && dxgi != null)
        {
            var sw = Stopwatch.StartNew();
            while (dxgi.FrameCount == 0 && sw.ElapsedMilliseconds < dxgiFirstFrameTimeoutMs)
            {
                Thread.Sleep(pollStepMs);
            }
            if (dxgi.FrameCount > 0)
            {
                error = null;
                return dxgi;
            }
            Console.WriteLine($"DXGI 启动 {dxgiFirstFrameTimeoutMs}ms 内未抓到有效帧，自动释放并回退至 GDI");
            dxgi.Dispose();
        }
        else if (!string.IsNullOrEmpty(dxgiError))
        {
            Console.WriteLine($"DXGI 初始化失败（{dxgiError}），自动回退至 GDI");
        }

        if (GdiScreenSampleSource.TryCreate(out var gdi, out error, columns, rows, Console.WriteLine) && gdi != null)
            return gdi;
        return null;
    }

    private static void FirmwareLog(string message) => Console.WriteLine("[固件] " + message);

    private static void OpenBrowser(string url, bool openInAppWindow) =>
        ConsoleBrowserLauncher.Open(url, openInAppWindow, msg => Console.Error.WriteLine(msg));

    private static string FindLayoutFile(string[] args, IDeviceDriverEntry[] drivers)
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
            return FindLayoutByName("generic-ansi-104.json")
                ?? throw new FileNotFoundException("layouts/generic-ansi-104.json not found.");
        }
        string? dmiLayout = FindDmiLayout();
        if (dmiLayout != null) return dmiLayout;
        foreach (var driver in drivers)
        {
            string? path = FindLayoutByName(driver.DefaultLayoutId + ".json");
            if (path != null) return path;
        }
        return FindLayoutByName("generic-ansi-104.json")
            ?? throw new FileNotFoundException("layouts/generic-ansi-104.json not found.");
    }

    private static string? FindDmiLayout()
    {
        try
        {
            string? devicesPath = FindFileUp("devices.json");
            if (devicesPath == null) return null;
            string? board = SystemBoardInfo.ReadBoard();
            if (string.IsNullOrWhiteSpace(board)) return null;
            string? profile = DeviceLayoutMap.ResolveProfile(File.ReadAllText(devicesPath), board,
                name => FindLayoutByName(name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name : name + ".json") != null);
            if (profile == null) return null;
            string fileName = profile.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? profile : profile + ".json";
            string? path = FindLayoutByName(fileName);
            if (path != null) Console.WriteLine($"[布局] DMI 主板 {board} 匹配 {profile}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? FindLayoutByName(string name) => FindFileUp(Path.Combine("layouts", name));

    private static string? FindFileUp(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(uint nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetFileType(IntPtr hFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllocConsole();

    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);

    private static void TryEnablePerMonitorV2DpiAwareness()
    {
        try
        {
            SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        }
        catch (EntryPointNotFoundException)
        {
        }
        catch (DllNotFoundException)
        {
        }
    }

    private static void RunMessageLoop()
    {
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PtX;
        public int PtY;
        public uint LPrivate;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)]
    private static extern int GetMessageW(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern IntPtr DispatchMessageW(ref Msg lpMsg);
}

/// <summary>托盘模式日志落盘：追加写单个文本文件，超限轮转到 .1 保留一份；写失败静默丢弃。</summary>
internal sealed class LogFileWriter : TextWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _path;
    private readonly long _maxBytes;
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private long _size;
    private bool _atLineStart = true;
    private bool _broken;

    public LogFileWriter(string path, long maxBytes)
    {
        _path = path;
        _maxBytes = maxBytes;
    }

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value) => Append(value.ToString());

    public override void Write(string? value)
    {
        if (!string.IsNullOrEmpty(value)) Append(value);
    }

    public override void WriteLine(string? value) => Append((value ?? "") + Environment.NewLine);

    public override void WriteLine() => Append(Environment.NewLine);

    private void Append(string text)
    {
        lock (_gate)
        {
            if (_broken || text.Length == 0) return;
            try
            {
                if (_writer == null) Open();
                if (_writer == null) return;
                string payload = PrefixLines(text);
                int bytes = Utf8NoBom.GetByteCount(payload);
                if (_size > 0 && _size + bytes > _maxBytes) Rotate();
                _writer.Write(payload);
                _writer.Flush();
                _size += bytes;
            }
            catch
            {
                _broken = true;
                try { _writer?.Dispose(); } catch { }
                _writer = null;
            }
        }
    }

    private string PrefixLines(string text)
    {
        // 行首补时间戳，兼容 Write 与 WriteLine 两种调用形态。
        var sb = new StringBuilder(text.Length + 32);
        int start = 0;
        while (start < text.Length)
        {
            if (_atLineStart)
            {
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff "));
                _atLineStart = false;
            }
            int newline = text.IndexOf('\n', start);
            if (newline < 0)
            {
                sb.Append(text, start, text.Length - start);
                break;
            }
            sb.Append(text, start, newline - start + 1);
            _atLineStart = true;
            start = newline + 1;
        }
        return sb.ToString();
    }

    private void Open()
    {
        string? dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
        _size = stream.Length;
        _writer = new StreamWriter(stream, Utf8NoBom);
    }

    private void Rotate()
    {
        try { _writer?.Dispose(); } catch { }
        _writer = null;
        string backup = _path + ".1";
        try
        {
            if (File.Exists(_path)) File.Move(_path, backup, overwrite: true);
        }
        catch
        {
            // 备份被占用时截断当前文件继续写。
            try { File.WriteAllBytes(_path, []); } catch { }
        }
        Open();
    }
}
