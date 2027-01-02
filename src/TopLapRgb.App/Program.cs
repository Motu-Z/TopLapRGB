using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Aula;
using TopLapRgb.Drivers.Langtu;
using TopLapRgb.Drivers.Rk;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;
using TopLapRgb.Platform.Windows.Hid;
using TopLapRgb.Platform.Windows.LampArray;

namespace TopLapRgb.App;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\TopLapRGB.SingleInstance";
    private const string ActivateEventName = @"Local\TopLapRGB.Activate";
    private const string StartupArgument = "--autostart";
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
            // 自启动拉起时已有实例在运行则静默退出，不抢前台也不弹控制台。
            if (!createdNew && args.Contains(StartupArgument)) return 0;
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
            AppLog.Error("[启动失败] " + ex);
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

    private static string LogDirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TopLapRgb");

    private static void RedirectLogToFile()
    {
        string logPath = Path.Combine(LogDirectoryPath, LogFileName);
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
        bool autostart = args.Contains(StartupArgument);

        IDeviceDriverEntry[] drivers = [new TongfangDriverEntry(FirmwareLog), new EcLogoDriverEntry(), new EcSingleZoneKeyboardDriverEntry(), new IteAuxDriverEntry(FirmwareLog), new EcLightbarDriverEntry(), new LampArrayDriverEntry(), new LangtuDriverEntry(), new RkDriverEntry(), new AulaDriverEntry()];
        var layout = KeyboardLayout.LoadFile(FindLayoutFile(args, drivers));

        WasapiLoopbackAudioSource.TryCreate(out var audioSource, out string? audioError);
        IScreenSampleSource? screenSource = CreateScreenSampleSource(out string? screenError, 9, 4);
        var powerMonitor = new SystemPowerStatusMonitor();
        var idleMonitor = new GlobalIdleMonitor();
        using var rawInput = new RawInputKeyboard(layout);

        var devices = new List<ILightingDevice>();
        var opened = new List<(ILightingDevice Device, string LeaseWarning, KeyboardLayout Layout)>();
        var deviceMessages = new List<string>();
        var acpiKeys = new List<int>();
        foreach (var entry in drivers)
        {
            int before = devices.Count;
            bool ok = entry.TryOpen(SelectDriverLayout(entry, layout), devices, out string detail);
            if (ok)
            {
                if (devices.Count > before && !string.IsNullOrEmpty(detail)) deviceMessages.Add(detail);
                if (devices.Count > before) acpiKeys.AddRange(entry.KnownAcpiBrightnessKeys);
            }
            else if (!string.IsNullOrEmpty(detail))
            {
                deviceMessages.Add(detail);
            }
            string warning = entry.LeaseWarning ?? "";
            for (int i = before; i < devices.Count; i++) opened.Add((devices[i], warning, SelectDeviceLayout(entry, devices[i], layout)));
        }
        string? deviceMessage = deviceMessages.Count > 0 ? string.Join("；", deviceMessages) : null;
        string leaseWarning = string.Join("; ", opened.Select(o => o.LeaseWarning).Where(w => w.Length > 0).Distinct());
        var activeDevices = opened.Select(o => o.Device).ToList();
        object activeDevicesGate = new();

        string statePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TopLapRgb",
            "toplaprgb-state.json");
        string[] deviceKeys = opened
            .OrderByDescending(o => o.Device.Capabilities.Primary != HwCapability.None)
            .Select(o => o.Device.Key.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var deviceKinds = new Dictionary<string, LegacyDeviceKind>(StringComparer.Ordinal);
        foreach (var o in opened)
        {
            var dev = o.Device;
            bool native = dev is INativeEffectDevice || dev.Capabilities.NativeEffects is { Count: > 0 };
            bool firmware = !native && dev.Firmware is { } fw && fw.State.Supported;
            deviceKinds[dev.Key.Value] = native ? LegacyDeviceKind.Native
                : firmware ? LegacyDeviceKind.Firmware
                : LegacyDeviceKind.Software;
        }
        var document = HotkeyConfigJson.ReadStateDocument(statePath, msg => AppLog.Info("[状态] " + msg), deviceKeys, deviceKinds);
        var hotkeys = HotkeyConfigJson.ReadFromStateFile(statePath, msg => AppLog.Info("[热键] " + msg));
        AppLog.SetLevel(document.Global.LogLevel);

        if (!rawInput.Start()) AppLog.Warn($"RawInput 不可用：{rawInput.LastError}");
        if (audioSource == null) AppLog.Warn($"音频频谱不可用：{audioError}");
        if (screenSource == null) AppLog.Warn($"屏幕采样不可用：{screenError}");
        if (opened.Count > 0)
            AppLog.Info($"硬件已挂载：{deviceMessage}");
        else if (!string.IsNullOrEmpty(deviceMessage))
            AppLog.Info($"硬件未挂载（虚拟画布模式）：{deviceMessage}");

        var saveGate = new SemaphoreSlim(1, 1);
        async Task PersistStateAsync(LightingStateDocument snapshot, CancellationToken token)
        {
            await saveGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                HotkeyConfigJson.WriteStateFile(statePath, snapshot, hotkeys);
            }
            finally
            {
                saveGate.Release();
            }
        }

        var deviceOptions = opened.Select(o => new RuntimeDeviceOptions
        {
            Device = o.Device,
            Layout = o.Layout,
            Firmware = o.Device.Firmware,
            LeaseWarning = o.LeaseWarning,
        }).ToList();
        // 未挂载任何硬件时保留一个虚拟画布槽，前端仍可预览与编辑 devices["default"]。
        if (deviceOptions.Count == 0)
            deviceOptions.Add(new RuntimeDeviceOptions { Device = null, Layout = layout });

        TopLapRgbServer? server = null;
        UserStartupRegistration? startupRegistration = CreateStartupRegistration();
        IReadOnlyList<RuntimeDeviceOptions> DiscoverDevices(string? path)
        {
            var known = new HashSet<string>(StringComparer.Ordinal);
            var currentServer = server;
            if (currentServer != null)
            {
                foreach (var view in currentServer.Runtime.GetDeviceViews())
                    if (view.Attached) known.Add(view.DeviceKey);
            }
            var found = new List<RuntimeDeviceOptions>();
            foreach (var entry in drivers)
            {
                // EC Logo / EC 直控灯带不随 HID 到达变化；其余驱动仅在到达路径命中自身过滤谓词时探测。
                if (entry is EcLogoDriverEntry or EcSingleZoneKeyboardDriverEntry or EcLightbarDriverEntry) continue;
                if (!string.IsNullOrEmpty(path) && !entry.InterfacePathFilter(path)) continue;
                var candidates = new List<ILightingDevice>();
                entry.TryOpen(SelectDriverLayout(entry, layout), candidates, out _);
                string warning = entry.LeaseWarning ?? "";
                foreach (var candidate in candidates)
                {
                    if (!known.Add(candidate.Key.Value))
                    {
                        try { candidate.Dispose(); } catch { }
                        continue;
                    }
                    lock (activeDevicesGate)
                    {
                        activeDevices.RemoveAll(d => string.Equals(d.Key.Value, candidate.Key.Value, StringComparison.Ordinal));
                        activeDevices.Add(candidate);
                    }
                    found.Add(new RuntimeDeviceOptions
                    {
                        Device = candidate,
                        Layout = SelectDeviceLayout(entry, candidate, layout),
                        Firmware = candidate.Firmware,
                        LeaseWarning = warning,
                    });
                }
            }
            return found;
        }

        // 未适配外接 HID 键盘仅用于设置页信息展示：排除驱动已接管接口、无标准键盘用法的设备及内部触控板。
        IReadOnlyList<UnadaptedHidDevice> DetectUnadaptedDevices()
        {
            var groups = new Dictionary<(ushort Vid, ushort Pid), (string? Name, bool Keyboard, bool Internal)>();
            foreach (var descriptor in HidEnumerator.Enumerate())
            {
                bool adapted = false;
                foreach (var entry in drivers)
                {
                    if (entry.InterfacePathFilter(descriptor.Path))
                    {
                        adapted = true;
                        break;
                    }
                }
                if (adapted) continue;
                string? name = descriptor.DeviceName;
                bool isInternal = !string.IsNullOrEmpty(name) && name.Contains("HIDI2C", StringComparison.OrdinalIgnoreCase);
                bool isKeyboard = descriptor.UsagePage == 0x01 && descriptor.Usage == 0x06;
                var key = (descriptor.VendorId, descriptor.ProductId);
                groups.TryGetValue(key, out var group);
                string? groupName = string.IsNullOrWhiteSpace(group.Name) ? name : group.Name;
                groups[key] = (groupName, group.Keyboard || isKeyboard, group.Internal || isInternal);
            }
            var result = new List<UnadaptedHidDevice>();
            foreach (var (key, group) in groups)
            {
                if (!group.Keyboard || group.Internal) continue;
                string name = (group.Name ?? "").Trim();
                if (name.Length == 0) name = "HID Keyboard";
                result.Add(new UnadaptedHidDevice(name, key.Vid, key.Pid));
            }
            return result.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(d => d.VendorId).ThenBy(d => d.ProductId).ToArray();
        }

        server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = document,
            Devices = deviceOptions,
            InterfacePathFilter = path =>
            {
                foreach (var entry in drivers)
                    if (entry.InterfacePathFilter(path)) return true;
                return false;
            },
            Audio = audioSource,
            Screen = screenSource,
            AcpiKeys = acpiKeys.Count > 0 ? acpiKeys.Distinct().OrderBy(k => k).ToArray() : null,
            Power = powerMonitor,
            Idle = idleMonitor,
            RawInput = rawInput,
            Hotkeys = hotkeys,
            HotkeysChanged = hk =>
            {
                saveGate.Wait();
                try
                {
                    hotkeys = hk;
                    HotkeyConfigJson.WriteHotkeysToStateFile(statePath, hk, msg => AppLog.Info("[热键] " + msg));
                }
                finally
                {
                    saveGate.Release();
                }
            },
            PreferredPort = document.Global.PreferredPort,
            Log = msg => AppLog.Write(LogLevels.Classify(msg), msg),
            LogLevelChanged = level => AppLog.SetLevel(level),
            LogDirectory = LogDirectoryPath,
            StartupEnabled = startupRegistration != null ? startupRegistration.IsEnabled : null,
            SetStartup = startupRegistration != null ? enabled => enabled ? startupRegistration.Enable() : startupRegistration.Disable() : null,
            StatePersistAsync = PersistStateAsync,
            HardwareRecoverer = failed =>
            {
                // 已持有单写者租约，直接重探测；新实例接管后由运行时释放旧实例。
                string failedKey = failed.Key.Value;
                foreach (var entry in drivers)
                {
                    var recovered = new List<ILightingDevice>();
                    if (!entry.TryOpen(SelectDriverLayout(entry, layout), recovered, out _)) continue;
                    ILightingDevice? match = null;
                    foreach (var candidate in recovered)
                    {
                        if (match == null && string.Equals(candidate.Key.Value, failedKey, StringComparison.Ordinal))
                            match = candidate;
                        else
                            candidate.Dispose();
                    }
                    if (match == null) continue;
                    lock (activeDevicesGate)
                    {
                        activeDevices.RemoveAll(d => string.Equals(d.Key.Value, failedKey, StringComparison.Ordinal));
                        activeDevices.Add(match);
                    }
                    return new HardwareRecoveryResult(match);
                }
                return null;
            },
            DeviceDiscoverer = DiscoverDevices,
            UnadaptedDevices = DetectUnadaptedDevices,
        });
        hotkeys = server.Runtime.GetHotkeys();

        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        object handBackGate = new();
        int powerExit = 0;
        void HandBackNow()
        {
            if (Volatile.Read(ref powerExit) != 0) return;
            lock (handBackGate)
            {
                ILightingDevice[] snapshot;
                lock (activeDevicesGate) snapshot = activeDevices.ToArray();
                foreach (var current in snapshot)
                {
                    bool needsHandBack = current.SoftwareStreaming || current.Faulted
                        || current is IDeviceIdleControl { IsIdleSleeping: true };
                    if (!needsHandBack) continue;
                    try
                    {
                        bool handed = current.HandBackToFirmware() || current.HandBackBestEffort();
                        if (!handed && !current.Faulted) handed = current.HandBackToFirmware();
                        if (!handed) AppLog.Error("[退出交还] 固件接管未确认：" + current.DriverId);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("[退出交还] 异常：" + ex.GetType().Name + " " + ex.Message);
                        try { current.HandBackBestEffort(); }
                        catch (Exception fallbackEx)
                        {
                            AppLog.Error("[退出交还] 兜底异常：" + fallbackEx.GetType().Name + " " + fallbackEx.Message);
                        }
                    }
                }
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
            AppLog.Error("[未处理异常] " + e.ExceptionObject);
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
        SuspendResumeNotification? powerNotification = null;
        async Task CleanupAsync()
        {
            try { powerNotification?.Dispose(); } catch { }
            try { SaveConsoleWindowPlacement(server.Runtime); } catch { }
            // 先停运行时（停帧循环并由 StopHardware 交还固件），再兜底交还未纳入运行时的设备；退出前交还可能被帧循环重新夺回。
            try
            {
                await server.StopAsync().ConfigureAwait(false);
            }
            finally
            {
                HandBackNow();
            }
            ILightingDevice[] remaining;
            lock (activeDevicesGate) remaining = activeDevices.ToArray();
            foreach (var current in remaining)
            {
                try { current.Dispose(); } catch { }
            }
            foreach (var entry in drivers) (entry as IDisposable)?.Dispose();
            audioSource?.Dispose();
            (screenSource as IDisposable)?.Dispose();
        }

        const int resumeRecoveryDelayMs = 1500;
        void OnSuspend()
        {
            try
            {
                server.SuspendOutput();
            }
            catch (Exception ex)
            {
                AppLog.Error($"休眠熄灯异常：{ex.Message}");
            }
        }
        void OnResume()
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
                    AppLog.Error($"唤醒恢复异常：{ex.Message}");
                }
            });
        }

        try
        {
            server.StartAsync().GetAwaiter().GetResult();
            powerNotification = new SuspendResumeNotification(OnSuspend, OnResume);
            if (!powerNotification.IsRegistered)
                AppLog.Error($"电源事件订阅失败：Win32 {powerNotification.LastError}");
            AppLog.Info($"TopLapRGB: {server.Url}");
            if (!args.Contains("--no-browser") && !autostart)
            {
                var openState = server.Runtime.GetGlobalStateSnapshot();
                OpenBrowser(server.Url, openState.OpenInAppWindow, openState.Window);
            }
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
                        var openState = server.Runtime.GetGlobalStateSnapshot();
                        OpenBrowser(server.Url, openState.OpenInAppWindow, openState.Window);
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
                tray.SessionEndingRequested = () =>
                {
                    Volatile.Write(ref powerExit, 1);
                    server.MarkPowerExit();
                    OnSuspend();
                };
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
        if (OnDemandScreenSampleSource.TryCreate(out var source, out error, columns, rows, msg => AppLog.Warn(msg)) && source != null)
            return source;
        return null;
    }

    private static UserStartupRegistration? CreateStartupRegistration()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return null;
        if (string.Equals(Path.GetFileNameWithoutExtension(exePath), "dotnet", StringComparison.OrdinalIgnoreCase)) return null;
        return new UserStartupRegistration(exePath, StartupArgument);
    }

    private static void FirmwareLog(string message) => AppLog.Info("[固件] " + message);

    private static void OpenBrowser(string url, bool openInAppWindow, WindowPlacementState? placement) =>
        ConsoleBrowserLauncher.Open(url, openInAppWindow, placement, msg => AppLog.Warn(msg));

    private static void SaveConsoleWindowPlacement(TopLapRgbRuntime runtime)
    {
        if (ConsoleBrowserLauncher.CapturePlacement(ConsoleTitle) is { } placement)
            runtime.RecordWindowPlacement(placement);
    }

    private static readonly ConcurrentDictionary<string, KeyboardLayout> DriverLayouts = new(StringComparer.Ordinal);

    private static KeyboardLayout SelectDriverLayout(IDeviceDriverEntry entry, KeyboardLayout fallback) =>
        entry.UsesFixedLayout ? LoadDriverLayout(entry.DefaultLayoutId) : fallback;

    private static KeyboardLayout LoadDriverLayout(string layoutId) =>
        DriverLayouts.GetOrAdd(layoutId, id => KeyboardLayout.LoadFile(
            FindLayoutByName(id + ".json") ?? throw new FileNotFoundException($"layouts/{id}.json not found.")));

    private static KeyboardLayout SelectDeviceLayout(IDeviceDriverEntry entry, ILightingDevice device, KeyboardLayout keyboardLayout)
    {
        if (entry.UsesFixedLayout) return SelectDriverLayout(entry, keyboardLayout);
        DeviceCapabilities caps = device.Capabilities;
        if (caps.ZoneCount <= 0) return keyboardLayout;
        if (caps.FormFactor == DeviceFormFactor.LampArray)
            return KeyboardLayout.CreateLinearZones($"lamp-array-{caps.ZoneCount}", $"LampArray ({caps.ZoneCount})", caps.ZoneCount);
        if (caps.FormFactor is DeviceFormFactor.Logo or DeviceFormFactor.LightBar)
        {
            string kind = caps.FormFactor == DeviceFormFactor.Logo ? "logo" : "lightbar";
            string label = caps.FormFactor == DeviceFormFactor.Logo ? "Logo" : $"LightBar ({caps.ZoneCount})";
            return KeyboardLayout.CreateLinearZones($"ec-{kind}-{caps.ZoneCount}", label, caps.ZoneCount);
        }
        return keyboardLayout;
    }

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
            string? devicesDirectory = FindDirectoryUp("devices");
            if (devicesDirectory == null) return null;
            string[] files = Directory.GetFiles(devicesDirectory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0) return null;
            string? board = SystemBoardInfo.ReadBoard();
            if (string.IsNullOrWhiteSpace(board)) return null;
            string[] jsons = files.Select(File.ReadAllText).ToArray();
            string? profile = DeviceLayoutMap.ResolveProfile(jsons, board,
                name => FindLayoutByName(name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name : name + ".json") != null);
            if (profile == null) return null;
            string fileName = profile.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? profile : profile + ".json";
            string? path = FindLayoutByName(fileName);
            if (path != null) AppLog.Info($"[布局] DMI 主板 {board} 匹配 {profile}");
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

    private static string? FindDirectoryUp(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, relativePath);
            if (Directory.Exists(candidate)) return candidate;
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
