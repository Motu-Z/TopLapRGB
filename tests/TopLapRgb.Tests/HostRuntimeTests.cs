using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;
using Xunit;

namespace TopLapRgb.Tests;

public class HostRuntimeTests
{
    private static FakeLightingDevice CreateDevice() => new();

    private static LightingStateDocument DeviceDocument(LightingState state, KeyboardLayout layout, ILightingDevice? device = null)
    {
        var document = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                Lifecycle = state.RunMode == RunMode.Idle ? AppLifecycle.Idle : AppLifecycle.Active,
                GlobalSpeedScale = state.GlobalSpeedScale,
                UseGlobalInput = state.UseGlobalInput,
                IdleTimeoutSeconds = state.IdleTimeoutSeconds,
                IdleFadeSeconds = state.IdleFadeSeconds,
                WakeFadeSeconds = 0,
                IdleAction = state.IdleAction,
                IdleEcoMaxFps = state.IdleEcoMaxFps,
                IdleEcoBrightnessCap = state.IdleEcoBrightnessCap,
                IdleEcoSpeedScale = state.IdleEcoSpeedScale,
                DcPolicy = state.DcPolicy,
                DcMaxFps = state.DcMaxFps,
                DcBrightnessCap = state.DcBrightnessCap,
                DcSpeedScale = state.DcSpeedScale,
                OpenInAppWindow = state.OpenInAppWindow,
                PreferredPort = state.PreferredPort,
                LastUsedPort = state.LastUsedPort,
            },
        };
        string key = device?.Key.Value ?? "default";
        document.Devices[key] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            SyncMode = "independent",
            CoordRect = new CoordRect(),
            Brightness = state.Brightness,
            ControlSource = state.RunMode == RunMode.FirmwareNative ? DeviceControlSource.Firmware : DeviceControlSource.Software,
            TargetFps = state.TargetFps,
            Layers = state.Layers,
        };
        return document;
    }

    private static (FakeLightingDevice Device, FakeFirmwareController Firmware) CreateFirmwareDevice(
        bool canWritePersist = true, string activePreset = "fw-3", params string[] failedPresets)
    {
        var firmware = new FakeFirmwareController
        {
            State = new FirmwareState(true, true, canWritePersist, activePreset,
            [
                new FirmwarePreset("fw-2", "呼吸", false, FirmwareColorBehavior.Palette7, false, true, FirmwareDirectionKind.None, "Breathing"),
                new FirmwarePreset("fw-3", "常亮", false, FirmwareColorBehavior.Palette7, true, true, FirmwareDirectionKind.Wave4, "Wave"),
                new FirmwarePreset("fw-51", "自定义画面", true, FirmwareColorBehavior.None, false, false, FirmwareDirectionKind.None, "Custom"),
            ]),
        };
        foreach (string preset in failedPresets) firmware.FailPresets.Add(preset);
        var device = new FakeLightingDevice(firmware)
        {
            Capabilities = new DeviceCapabilities(
                HwCapability.PerKey,
                0,
                DeviceFormFactor.Keyboard,
                SupportsCalibration: true,
                SupportsFirmwareRead: firmware.State.CanRead,
                SupportsFirmwarePersist: firmware.State.CanWritePersist,
                SupportsIdleControl: true),
        };
        return (device, firmware);
    }

    private static async Task<bool> WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }

    private static bool[] Snapshot(List<bool> events)
    {
        lock (events) return [.. events];
    }

    private static string[] Snapshot(List<string> logs)
    {
        lock (logs) return [.. logs];
    }

    private static async Task<byte[]> ReceiveBinaryAsync(ClientWebSocket socket, int timeoutMs)
    {
        var buffer = new byte[8192];
        using var cts = new CancellationTokenSource(timeoutMs);
        var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
        Assert.Equal(WebSocketMessageType.Binary, result.MessageType);
        Assert.True(result.EndOfMessage);
        return buffer.AsSpan(0, result.Count).ToArray();
    }

    private static async Task<byte[]> ReceiveUntilAsync(ClientWebSocket socket, Func<byte[], bool> predicate, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            int remaining = Math.Max(1, timeoutMs - (int)sw.ElapsedMilliseconds);
            byte[] msg;
            try
            {
                msg = await ReceiveBinaryAsync(socket, remaining);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            if (predicate(msg)) return msg;
        }
        throw new TimeoutException($"未在 {timeoutMs}ms 内收到匹配的 WebSocket 消息");
    }

    private static TopLapRgbRuntime CreateRuntime(ILightingDevice device, Func<bool> demand, List<bool> events, List<string> logs,
        IAcpiKeyEventSource? acpiKeys = null, HotkeyConfig? hotkeys = null, IGlobalHotkeySource? globalKeys = null)
    {
        var layout = TestLayouts.Generic();
        var state = DefaultState.Create();
        state.RunMode = RunMode.ActiveSoftware;
        var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = demand,
            AcpiKeyEvents = acpiKeys,
            GlobalHotkeyEvents = globalKeys,
            Hotkeys = hotkeys,
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
        runtime.SoftwareOutputChanged += active =>
        {
            lock (events) events.Add(active);
        };
        return runtime;
    }

    private sealed class FakeGlobalHotkeySource : IGlobalHotkeySource, IAsyncDisposable
    {
        private readonly object _gate = new();
        private readonly Dictionary<(int Modifiers, int VirtualKey), Action> _handlers = new();
        private readonly List<Subscription> _subscriptions = new();
        private readonly List<(int Modifiers, int VirtualKey)> _attempted = new();

        public HashSet<(int Modifiers, int VirtualKey)> Rejected { get; } = new();
        public bool Disposed { get; private set; }
        public int StartCount { get; private set; }

        public (int Modifiers, int VirtualKey)[] AttemptedKeys
        {
            get { lock (_gate) return _attempted.ToArray(); }
        }

        public (int Modifiers, int VirtualKey)[] ActiveKeys
        {
            get { lock (_gate) return _handlers.Keys.ToArray(); }
        }

        public bool AllSubscriptionsDisposed
        {
            get { lock (_gate) return _subscriptions.All(s => s.Disposed); }
        }

        public void Start()
        {
            lock (_gate) StartCount++;
        }

        public IDisposable? Subscribe(int modifiers, int virtualKey, Action handler)
        {
            lock (_gate)
            {
                var key = (modifiers, virtualKey);
                _attempted.Add(key);
                if (Rejected.Contains(key) || _handlers.ContainsKey(key)) return null;
                _handlers[key] = handler;
                var subscription = new Subscription(this, key, handler);
                _subscriptions.Add(subscription);
                return subscription;
            }
        }

        public void Raise(int modifiers, int virtualKey)
        {
            Action? handler;
            lock (_gate) _handlers.TryGetValue((modifiers, virtualKey), out handler);
            handler?.Invoke();
        }

        private void Remove((int Modifiers, int VirtualKey) key, Action handler)
        {
            lock (_gate)
            {
                if (_handlers.TryGetValue(key, out var existing) && existing == handler) _handlers.Remove(key);
            }
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        internal sealed class Subscription : IDisposable
        {
            private FakeGlobalHotkeySource? _owner;
            private readonly Action _handler;
            private readonly (int Modifiers, int VirtualKey) _key;

            public Subscription(FakeGlobalHotkeySource owner, (int Modifiers, int VirtualKey) key, Action handler)
            {
                _owner = owner;
                _key = key;
                _handler = handler;
            }

            public bool Disposed { get; private set; }

            public void Dispose()
            {
                var owner = Interlocked.Exchange(ref _owner, null);
                if (owner == null) return;
                Disposed = true;
                owner.Remove(_key, _handler);
            }
        }
    }

    private static TopLapRgbRuntime CreateRuntime(KeyboardLayout layout, LightingState state, ILightingDevice device,
        Func<bool> demand, List<string> logs, Func<ILightingDevice, HardwareRecoveryResult?>? recoverer = null)
    {
        return new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = demand,
            HardwareRecoverer = recoverer,
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
    }

    private static TopLapRgbRuntime CreateRecoverableRuntime(KeyboardLayout layout, LightingState state, ILightingDevice device,
        List<string> logs, Func<ILightingDevice, HardwareRecoveryResult?> recoverer, List<TimeSpan> delays)
    {
        var runtime = CreateRuntime(layout, state, device, () => true, logs, recoverer);
        runtime.RecoveryDelay = (delay, token) =>
        {
            lock (delays) delays.Add(delay);
            return Task.Delay(10, token);
        };
        return runtime;
    }

    private static LightingState StaticLayerState(int targetFps, int idleTimeoutSeconds)
    {
        var state = DefaultState.Create();
        state.RunMode = RunMode.ActiveSoftware;
        state.TargetFps = targetFps;
        state.IdleTimeoutSeconds = idleTimeoutSeconds;
        state.IdleFadeSeconds = 0;
        state.Layers =
        [
            new LayerState
            {
                Id = "l1",
                Effect = "static",
                Params = new Dictionary<string, string> { ["color"] = "#ff0000" },
            },
        ];
        return state;
    }

    private static LightingState WaveLayerState(int targetFps, int idleTimeoutSeconds)
    {
        var state = DefaultState.Create();
        state.RunMode = RunMode.ActiveSoftware;
        state.TargetFps = targetFps;
        state.IdleTimeoutSeconds = idleTimeoutSeconds;
        state.IdleFadeSeconds = 0;
        return state;
    }

    private sealed class FakeAcpiKeyEventSource : IAcpiKeyEventSource, IAsyncDisposable
    {
        private readonly object _gate = new();
        private readonly Dictionary<int, List<Action<int>>> _handlers = new();
        private readonly List<Subscription> _subscriptions = new();

        public bool Disposed { get; private set; }

        public int[] SubscribedCodes
        {
            get { lock (_gate) return _subscriptions.Select(s => s.Code).ToArray(); }
        }

        public bool AllSubscriptionsDisposed
        {
            get { lock (_gate) return _subscriptions.All(s => s.Disposed); }
        }

        public IDisposable Subscribe(int code, Action<int> handler)
        {
            lock (_gate)
            {
                if (!_handlers.TryGetValue(code, out var list))
                {
                    list = new List<Action<int>>();
                    _handlers[code] = list;
                }
                list.Add(handler);
                var subscription = new Subscription(this, code, handler);
                _subscriptions.Add(subscription);
                return subscription;
            }
        }

        public void Raise(int code)
        {
            Action<int>[] handlers;
            lock (_gate)
            {
                if (!_handlers.TryGetValue(code, out var list) || list.Count == 0) return;
                handlers = list.ToArray();
            }
            foreach (var handler in handlers) handler(code);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        private void Remove(int code, Action<int> handler)
        {
            lock (_gate)
            {
                if (!_handlers.TryGetValue(code, out var list)) return;
                list.Remove(handler);
                if (list.Count == 0) _handlers.Remove(code);
            }
        }

        internal sealed class Subscription : IDisposable
        {
            private FakeAcpiKeyEventSource? _owner;
            private readonly Action<int> _handler;

            public Subscription(FakeAcpiKeyEventSource owner, int code, Action<int> handler)
            {
                _owner = owner;
                Code = code;
                _handler = handler;
            }

            public int Code { get; }
            public bool Disposed { get; private set; }

            public void Dispose()
            {
                var owner = Interlocked.Exchange(ref _owner, null);
                if (owner == null) return;
                Disposed = true;
                owner.Remove(Code, _handler);
            }
        }
    }

    [Fact]
    public async Task Runtime_NoConsoleDemand_KeepsHardwareRenderingWithoutBroadcast()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 0;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        int broadcast = 0;
        runtime.FrameRendered += (_, _, _) => Interlocked.Increment(ref broadcast);
        runtime.Start();

        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.Contains(true, Snapshot(events));
        Assert.True(await WaitUntil(() => keyboard.SubmitCalls > 0, 2000));
        Assert.Equal(0, Volatile.Read(ref broadcast));

        await Task.Delay(1800);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Equal(0, Volatile.Read(ref broadcast));

        Volatile.Write(ref demand, 1);
        Assert.True(await WaitUntil(() => Volatile.Read(ref broadcast) > 0, 2000));

        await runtime.StopAsync();
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Contains(false, Snapshot(events));
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("交还固件失败"));
    }

    [Fact]
    public async Task Runtime_IdleMode_Blackout_KeepsSoftwareStreamingAndWritesBlack()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(await WaitUntil(() => keyboard.SubmitCalls > 0, 2000));

        int handBacksBefore = keyboard.HandBackCalls;
        var next = runtime.GetStateSnapshot();
        next.RunMode = RunMode.Idle;
        runtime.ApplyState(next);

        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming
            && keyboard.LastSubmittedFrame is { Length: > 0 } frame
            && frame.All(p => p.R == 0f && p.G == 0f && p.B == 0f), 2000));
        Assert.Equal(handBacksBefore, keyboard.HandBackCalls);

        int submitsIdle = keyboard.SubmitCalls;
        await Task.Delay(150);
        Assert.Equal(submitsIdle, keyboard.SubmitCalls);

        next = runtime.GetStateSnapshot();
        next.RunMode = RunMode.ActiveSoftware;
        runtime.ApplyState(next);
        Assert.True(await WaitUntil(() => keyboard.SubmitCalls > submitsIdle, 2000));
        Assert.Equal(handBacksBefore, keyboard.HandBackCalls);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_SuspendOutput_BlackoutsWithoutHandingBack()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming
            && keyboard.LastSubmittedFrame is { Length: > 0 } lit
            && lit.Any(p => p.R > 0f), 2000));

        int handBacksBefore = keyboard.HandBackCalls;
        runtime.SuspendOutput();
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Equal(handBacksBefore, keyboard.HandBackCalls);
        Assert.True(await WaitUntil(() => keyboard.LastSubmittedFrame is { Length: > 0 } black
            && black.All(p => p.R == 0f && p.G == 0f && p.B == 0f), 2000));

        Assert.True(runtime.ResumeOutput());
        Assert.True(await WaitUntil(() => keyboard.LastSubmittedFrame is { Length: > 0 } lit2
            && lit2.Any(p => p.R > 0f), 2000));
        Assert.Equal(handBacksBefore, keyboard.HandBackCalls);
        await runtime.StopAsync();
        Assert.True(keyboard.HandBackCalls >= 1);
    }

    [Fact]
    public async Task Runtime_PowerExitStop_KeepsLightsOff()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming
            && keyboard.LastSubmittedFrame is { Length: > 0 } lit
            && lit.Any(p => p.R > 0f), 2000));

        int handBacksBefore = keyboard.HandBackCalls;
        runtime.MarkPowerExit();
        runtime.SuspendOutput();
        await runtime.StopAsync();
        Assert.Equal(handBacksBefore, keyboard.HandBackCalls);
    }

    [Fact]
    public async Task Runtime_GlobalIdle_GatesSoftwareSlotOnly()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.WithLeds(4);
        var (firmwareKeyboard, _) = CreateFirmwareDevice();
        var softwareKeyboard = new FakeLightingDevice(key: "hid:FAKE:0002:0:0");
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0 } };
        doc.Devices[firmwareKeyboard.Key.Value] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            ControlSource = DeviceControlSource.Firmware,
            Layers = DefaultState.Create().Layers,
        };
        doc.Devices[softwareKeyboard.Key.Value] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            Layers = DefaultState.Create().Layers,
        };
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices =
            [
                new RuntimeDeviceOptions { Device = firmwareKeyboard, Layout = layout },
                new RuntimeDeviceOptions { Device = softwareKeyboard, Layout = layout },
            ],
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => softwareKeyboard.SoftwareStreaming, 2000));
        Assert.False(firmwareKeyboard.SoftwareStreaming);
        Assert.Equal(DeviceControlSource.Firmware, runtime.GetDeviceState(firmwareKeyboard.Key.Value)!.ControlSource);

        var global = runtime.GetGlobalStateSnapshot();
        global.Lifecycle = AppLifecycle.Idle;
        runtime.ApplyGlobalState(global);
        Assert.True(await WaitUntil(() => softwareKeyboard.SoftwareStreaming
            && softwareKeyboard.LastSubmittedFrame is { Length: > 0 } frame
            && frame.All(p => p.R == 0f && p.G == 0f && p.B == 0f), 2000));
        Assert.Equal(0, softwareKeyboard.HandBackCalls);
        Assert.Equal(DeviceControlSource.Firmware, runtime.GetDeviceState(firmwareKeyboard.Key.Value)!.ControlSource);
        Assert.Equal(DeviceControlSource.Software, runtime.GetDeviceState(softwareKeyboard.Key.Value)!.ControlSource);

        global = runtime.GetGlobalStateSnapshot();
        global.Lifecycle = AppLifecycle.Active;
        runtime.ApplyGlobalState(global);
        Assert.True(await WaitUntil(() => softwareKeyboard.LastSubmittedFrame is { Length: > 0 } frame2
            && frame2.Any(p => p.R > 0f), 2000));
        Assert.False(firmwareKeyboard.SoftwareStreaming);
        Assert.Equal(0, firmwareKeyboard.BeginCalls);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_FirmwareNativeMode_NeverEntersCustomFrame()
    {
        using var marker = new TempMarkerScope();
        var (keyboard, _) = CreateFirmwareDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var layout = TestLayouts.Generic();
        var state = DefaultState.Create();
        state.RunMode = RunMode.FirmwareNative;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, keyboard),
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => Volatile.Read(ref demand) == 1,
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
        runtime.Start();
        await Task.Delay(300);
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Empty(Snapshot(events));
        Assert.Equal(0, keyboard.BeginCalls);
        Assert.Equal(0, keyboard.SubmitCalls);
        Assert.Equal(0, keyboard.SaveCalls);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_ReportsFrameBudgetOnStop()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        await Task.Delay(150);
        await runtime.StopAsync();
        Assert.Contains(Snapshot(logs), l => l.Contains("帧预算") && l.Contains("p95=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Runtime_IdleTimeout_WritesSingleBlackFrameThenStopsUntilActivity()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var layout = TestLayouts.Generic();
        var state = new LightingState
        {
            IdleTimeoutSeconds = 1,
            IdleFadeSeconds = 0,
            IdleAction = LightingOptions.IdleActionOff,
            TargetFps = 30,
            Layers =
            [
                new LayerState
                {
                    Id = "l1",
                    Effect = "static-solid",
                    Params = new Dictionary<string, string> { ["color"] = "#ff0000" },
                },
            ],
        };
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, keyboard),
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => Volatile.Read(ref demand) == 1,
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
        var frames = new List<RgbColor[]>();
        runtime.FrameRendered += (_, _, frame) =>
        {
            lock (frames) frames.Add(frame.ToArray());
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(await WaitUntil(() =>
        {
            lock (frames) return frames.Count > 0 && frames[^1].Any(c => c.R > 0);
        }, 2000));

        Assert.True(await WaitUntil(() =>
        {
            lock (frames) return frames.Count > 0 && frames[^1].All(c => c.R == 0 && c.G == 0 && c.B == 0);
        }, 3000));
        int frameCountIdle;
        lock (frames) frameCountIdle = frames.Count;
        int outputCountIdle = keyboard.SubmitCalls;
        await Task.Delay(400);
        lock (frames) Assert.Equal(frameCountIdle, frames.Count);
        Assert.Equal(outputCountIdle, keyboard.SubmitCalls);

        var preserved = runtime.GetStateSnapshot();
        Assert.Equal(1, preserved.IdleTimeoutSeconds);
        Assert.Equal("static-solid", preserved.Layers[0].Effect);

        runtime.Trigger(0, true);
        Assert.True(await WaitUntil(() =>
        {
            lock (frames) return frames.Count > frameCountIdle && frames[^1].Any(c => c.R > 0);
        }, 2000));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_IdleTimeout_FadesOutBeforeIdleSleepAndRestoresOnWake()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var device = new FakeRecoveryLightingDevice();
        var state = new LightingState
        {
            IdleTimeoutSeconds = 1,
            IdleFadeSeconds = 1,
            IdleAction = LightingOptions.IdleActionOff,
            TargetFps = 30,
            Layers =
            [
                new LayerState
                {
                    Id = "l1",
                    Effect = "static-solid",
                    Params = new Dictionary<string, string> { ["color"] = "#ff0000" },
                },
            ],
        };
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
        });
        var frames = new List<RgbColor[]>();
        runtime.FrameRendered += (_, _, frame) =>
        {
            lock (frames) frames.Add(frame.ToArray());
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => device.SubmitCalls > 0, 2000));
        Assert.True(await WaitUntil(() =>
        {
            lock (frames) return frames.Count > 0 && frames[^1].Any(c => c.R > 0);
        }, 2000));
        int submitsBeforeIdle = device.SubmitCalls;

        Assert.True(await WaitUntil(() =>
        {
            if (!device.IsIdleSleeping) return false;
            lock (frames) return frames.Count > 0 && frames[^1][0].R == 0;
        }, 5000));
        Assert.True(device.SubmitCalls - submitsBeforeIdle > 2);
        lock (frames)
        {
            Assert.Contains(frames, f => f[0].R > 0 && f[0].R < 255);
            Assert.Equal(0, frames[^1][0].R);
        }

        runtime.Trigger(0, true);
        Assert.True(await WaitUntil(() => !device.IsIdleSleeping && device.SoftwareStreaming, 2000));
        Assert.Equal(1, device.ExitIdleCalls);
        Assert.True(await WaitUntil(() =>
        {
            lock (frames) return frames[^1][0].R == 255;
        }, 2000));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_InputDeviceCountZero_WakesFromIdleSleepAndKeepsRunning()
    {
        var layout = TestLayouts.Generic();
        var state = StaticLayerState(30, 1);
        state.IdleAction = LightingOptions.IdleActionOff;
        var device = new FakeRecoveryLightingDevice();
        var input = new FakeInputDeviceStatus();
        var logs = new List<string>();
        var frames = new List<RgbColor[]>();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
            InputStatus = input,
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
        runtime.FrameRendered += (_, _, frame) =>
        {
            lock (frames) frames.Add(frame.ToArray());
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => device.SubmitCalls > 0, 2000));
        Assert.True(await WaitUntil(() => device.IsIdleSleeping, 3500));
        Assert.False(device.SoftwareStreaming);

        int submitsBeforeWake = device.SubmitCalls;
        input.Devices = 0;
        Assert.True(await WaitUntil(() => !device.IsIdleSleeping && device.SoftwareStreaming, 2000));
        Assert.Equal(1, device.ExitIdleCalls);
        Assert.True(await WaitUntil(() => device.SubmitCalls > submitsBeforeWake, 2000));

        await Task.Delay(1500);
        Assert.False(device.IsIdleSleeping);
        Assert.True(device.SoftwareStreaming);
        Assert.Contains(Snapshot(logs), l => l.Contains("输入监听不可用"));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_DeviceStateEditWhileIdle_IsKeptAfterWake()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var keyboard = CreateDevice();
        var state = StaticLayerState(30, 1);
        state.IdleAction = LightingOptions.IdleActionOff;
        state.WakeFadeSeconds = 0;
        var frames = new List<RgbColor[]>();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, keyboard),
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
        });
        runtime.FrameRendered += (_, _, frame) =>
        {
            lock (frames) frames.Add(frame.ToArray());
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(await WaitUntil(() =>
        {
            lock (frames) return frames.Count > 0 && frames[^1].All(c => c.R == 0 && c.G == 0 && c.B == 0);
        }, 3000));
        int idleFrames;
        lock (frames) idleFrames = frames.Count;

        var edited = runtime.GetDeviceState(keyboard.Key.Value)!;
        edited.Brightness = 0.5;
        edited.Layers[0].Params!["color"] = "#00ff00";
        Assert.True(runtime.ApplyDeviceState(keyboard.Key.Value, edited));

        Assert.True(await WaitUntil(() =>
        {
            lock (frames) return frames.Count > idleFrames && frames[^1].Any(c => c.G > 0 && c.R == 0);
        }, 2000));
        var preserved = runtime.GetDeviceState(keyboard.Key.Value)!;
        Assert.Equal(0.5, preserved.Brightness);
        Assert.Equal("#00ff00", preserved.Layers[0].Params!["color"]);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_AttachDevice_DoesNotInheritIdleBlackout()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var first = CreateDevice();
        var state = StaticLayerState(30, 1);
        state.WakeFadeSeconds = 0;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, first),
            Devices = [new RuntimeDeviceOptions { Device = first, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => first.SoftwareStreaming, 2000));
        for (int i = 0; i < 12; i++)
        {
            runtime.NotifyUserActivity();
            await Task.Delay(100);
        }

        var second = new FakeLightingDevice(key: "hid:FAKE:0003:0:0");
        Assert.True(runtime.AttachDevice(second, layout));
        Assert.True(await WaitUntil(() => second.SubmitCalls > 0, 2000));
        await Task.Delay(300);
        var frame = second.LastSubmittedFrame;
        Assert.NotNull(frame);
        Assert.Contains(frame!, p => p.R > 0f);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_ResumeOutput_WakesIdleDeviceAndRestoresFrames()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var device = new FakeRecoveryLightingDevice();
        var state = StaticLayerState(30, 1);
        state.IdleAction = LightingOptions.IdleActionOff;
        state.WakeFadeSeconds = 0;
        var frames = new List<RgbColor[]>();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
        });
        runtime.FrameRendered += (_, _, frame) =>
        {
            lock (frames) frames.Add(frame.ToArray());
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => device.IsIdleSleeping, 4000));
        int handBacksBefore = device.HandBackCalls;
        runtime.SuspendOutput();
        Assert.True(device.IsIdleSleeping);
        Assert.Equal(handBacksBefore, device.HandBackCalls);
        Assert.True(runtime.ResumeOutput());
        Assert.True(await WaitUntil(() => !device.IsIdleSleeping && device.SoftwareStreaming, 2000));
        Assert.True(await WaitUntil(() =>
        {
            lock (frames) return frames.Count > 0 && frames[^1].Any(c => c.R > 0);
        }, 2000));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_Calibration_ApplyOverridesPersistsAndRestoreClears()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-runtime-overrides-" + Guid.NewGuid().ToString("N"));
        try
        {
            var layout = TestLayouts.Generic();
            var state = StaticLayerState(30, 1);
            var device = new FakeRecoveryLightingDevice();
            var store = new KeyOverrideStore(dir);
            await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
            {
                State = DeviceDocument(state, layout, device),
                Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
                Audio = new StubAudio(),
                Screen = new StubScreen(),
                Telemetry = new StubTelemetry(),
                FrameDemand = () => true,
                KeyOverrideStore = store,
            });
            runtime.Start();
            Assert.True(runtime.StartCalibration(KeyCalibrationMode.Check, out _, out string? error), error);
            Assert.True(runtime.StepCalibration("to_sweep", "layout", null, null, out var snap, out error), error);
            Assert.Equal(KeyCalibrationMode.Layout, snap.Mode);
            Assert.Equal("Esc", snap.CurrentKeyId);

            Assert.True(runtime.StepCalibration("layout_ok", null, null, null, out snap, out error), error);
            Assert.True(runtime.StepCalibration("apply_overrides", null, null, null, out snap, out error), error);
            Assert.NotNull(snap.LocalOverrides);
            Assert.Equal(21, snap.LocalOverrides!["Esc"]);
            Assert.Equal(21, device.LastOverrides["Esc"]);
            Assert.Equal(21, store.Load(device.Key)["Esc"]);
            Assert.True(File.Exists(store.GetPath(device.Key)));

            Assert.True(runtime.StepCalibration("restore_defaults", null, null, null, out snap, out error), error);
            Assert.NotNull(snap.LocalOverrides);
            Assert.Empty(snap.LocalOverrides!);
            Assert.Empty(snap.KeyOverrides!);
            Assert.Empty(device.LastOverrides);
            Assert.False(File.Exists(store.GetPath(device.Key)));

            runtime.StopCalibration();
            await runtime.StopAsync();
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Runtime_Calibration_DoesNotEnterIdleSleepAndRestoresStreaming()
    {
        var layout = TestLayouts.Generic();
        var state = StaticLayerState(30, 1);
        var device = new FakeRecoveryLightingDevice();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => device.SubmitCalls > 0, 2000));
        Assert.True(runtime.StartCalibration(KeyCalibrationMode.Check, out var snapshot, out string? error), error);
        Assert.NotNull(snapshot);

        await Task.Delay(1800);
        Assert.False(device.IsIdleSleeping);
        Assert.True(device.SoftwareStreaming);
        Assert.Equal(0, device.EnterIdleCalls);

        int beforeStop = device.SubmitCalls;
        runtime.StopCalibration();
        Assert.False(device.IsIdleSleeping);
        Assert.True(device.SoftwareStreaming);
        Assert.True(await WaitUntil(() => device.SubmitCalls > beforeStop, 2000));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_StartCalibration_WakesDeviceFromIdleSleep_AndRestoresOnExit()
    {
        var layout = TestLayouts.Generic();
        var state = StaticLayerState(30, 1);
        state.IdleAction = LightingOptions.IdleActionOff;
        var device = new FakeRecoveryLightingDevice();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => device.IsIdleSleeping, 3500));
        Assert.False(device.SoftwareStreaming);

        Assert.True(runtime.StartCalibration(KeyCalibrationMode.Check, out var snapshot, out string? error), error);
        Assert.NotNull(snapshot);
        Assert.False(device.IsIdleSleeping);
        Assert.True(device.SoftwareStreaming);
        Assert.Equal(1, device.ExitIdleCalls);

        int beforeStop = device.SubmitCalls;
        runtime.StopCalibration();
        Assert.False(device.IsIdleSleeping);
        Assert.True(device.SoftwareStreaming);
        Assert.True(await WaitUntil(() => device.SubmitCalls > beforeStop, 2000));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_AcpiKeyCode_AdjustsBrightnessAndReentersSoftwareStream()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeAcpiKeyEventSource();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings =
            [
                new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown },
                new HotkeyBinding { Code = 178, Action = HotkeyAction.BrightnessUp },
            ],
        };
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs, source, hotkeys);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        await Task.Delay(150);

        int mark = keyboard.ReenterCalls;
        source.Raise(177);
        Assert.Equal(0.75, runtime.GetStateSnapshot().Brightness, 6);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Equal(mark + 1, keyboard.ReenterCalls);
        Assert.Contains(Snapshot(logs), l => l.Contains("ACPI 热键 177"));

        source.Raise(178);
        Assert.Equal(1.0, runtime.GetStateSnapshot().Brightness, 6);
        source.Raise(178);
        Assert.Equal(1.0, runtime.GetStateSnapshot().Brightness, 6);
        await runtime.StopAsync();
        Assert.True(source.AllSubscriptionsDisposed);
        Assert.False(source.Disposed);
    }

    [Fact]
    public async Task Runtime_CustomHotkeys_UseConfiguredBindingsAndStep()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeAcpiKeyEventSource();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 10,
            Bindings =
            [
                new HotkeyBinding { Code = 200, Action = HotkeyAction.BrightnessDown },
                new HotkeyBinding { Code = 201, Action = HotkeyAction.BrightnessUp },
            ],
        };
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs, source, hotkeys);
        runtime.Start();
        int[] expectedCodes = [200, 201];
        Assert.Equal(expectedCodes, source.SubscribedCodes.OrderBy(c => c).ToArray());
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        await Task.Delay(150);

        int mark = keyboard.ReenterCalls;
        source.Raise(200);
        Assert.Equal(0.9, runtime.GetStateSnapshot().Brightness, 6);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Equal(mark + 1, keyboard.ReenterCalls);
        Assert.Contains(Snapshot(logs), l => l.Contains("ACPI 热键 200"));

        source.Raise(201);
        Assert.Equal(1.0, runtime.GetStateSnapshot().Brightness, 6);
        source.Raise(177);
        Assert.Equal(1.0, runtime.GetStateSnapshot().Brightness, 6);
        Assert.Null(runtime.OwnedKeySource);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_HotkeysDisabled_DoesNotSubscribeOrCreateOwnedSource()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var events = new List<bool>();
        var logs = new List<string>();
        var hotkeys = new HotkeyConfig
        {
            Enabled = false,
            BrightnessStepPercent = 25,
            Bindings = [new HotkeyBinding { Code = 200, Action = HotkeyAction.BrightnessDown }],
        };
        var source = new FakeAcpiKeyEventSource();
        await using (var injected = CreateRuntime(keyboard, () => false, events, logs, source, hotkeys))
        {
            injected.Start();
            await Task.Delay(100);
            Assert.Empty(source.SubscribedCodes);
            source.Raise(200);
            Assert.Equal(1.0, injected.GetStateSnapshot().Brightness, 6);
            await injected.StopAsync();
            Assert.False(source.Disposed);
            Assert.Null(injected.OwnedKeySource);
        }
        await using (var standalone = CreateRuntime(keyboard, () => false, events, logs, null, hotkeys))
        {
            standalone.Start();
            Assert.Null(standalone.OwnedKeySource);
            await standalone.StopAsync();
            Assert.Null(standalone.OwnedKeySource);
        }
    }

    [Fact]
    public async Task Runtime_InjectedKeySource_IsNotDisposedOnStop()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeAcpiKeyEventSource();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings =
            [
                new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown },
                new HotkeyBinding { Code = 178, Action = HotkeyAction.BrightnessUp },
            ],
        };
        await using var runtime = CreateRuntime(keyboard, () => false, events, logs, source, hotkeys);
        runtime.Start();
        int[] expectedCodes = [177, 178];
        Assert.Equal(expectedCodes, source.SubscribedCodes.OrderBy(c => c).ToArray());
        Assert.Null(runtime.OwnedKeySource);
        await runtime.StopAsync();
        Assert.True(source.AllSubscriptionsDisposed);
        Assert.False(source.Disposed);
        Assert.Null(runtime.OwnedKeySource);
    }

    [Fact]
    public async Task Runtime_StandaloneKeySource_IsDisposedOnStop()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var events = new List<bool>();
        var logs = new List<string>();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown }],
        };
        await using var runtime = CreateRuntime(keyboard, () => false, events, logs, null, hotkeys);
        runtime.Start();
        var owned = runtime.OwnedKeySource;
        Assert.NotNull(owned);
        Assert.False(owned!.Disposed);
        await runtime.StopAsync();
        Assert.True(owned.Disposed);
        Assert.Null(runtime.OwnedKeySource);
    }

    [Fact]
    public async Task Runtime_GlobalHotkeys_ToggleLighting_SwitchesRunModeAndKeepsLayers()
    {
        using var marker = new TempMarkerScope();
        var (keyboard, _) = CreateFirmwareDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeGlobalHotkeySource();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [],
            GlobalBindings =
            [
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 120, Action = HotkeyAction.ToggleLighting },
            ],
        };
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs, null, hotkeys, source);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        var before = runtime.GetStateSnapshot();
        Assert.Equal(RunMode.ActiveSoftware, before.RunMode);

        source.Raise(3, 120);
        var idle = runtime.GetStateSnapshot();
        Assert.Equal(RunMode.Idle, idle.RunMode);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.True(await WaitUntil(() => keyboard.LastSubmittedFrame is { Length: > 0 } frame
            && frame.All(p => p.R == 0f && p.G == 0f && p.B == 0f), 2000));
        Assert.Equal(0, keyboard.HandBackCalls);
        Assert.Equal(before.Layers.Count, idle.Layers.Count);
        Assert.Equal(before.Layers[0].Effect, idle.Layers[0].Effect);
        Assert.Equal(before.Layers[0].Params!.Count, idle.Layers[0].Params!.Count);
        foreach (var pair in before.Layers[0].Params!) Assert.Equal(pair.Value, idle.Layers[0].Params![pair.Key]);
        Assert.Equal(1.0, idle.Brightness, 6);

        source.Raise(3, 120);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));

        var native = runtime.GetStateSnapshot();
        native.RunMode = RunMode.FirmwareNative;
        runtime.ApplyState(native);
        Assert.Equal(RunMode.FirmwareNative, runtime.GetStateSnapshot().RunMode);
        Assert.False(keyboard.SoftwareStreaming);
        source.Raise(3, 120);
        Assert.Equal(RunMode.Idle, runtime.GetStateSnapshot().RunMode);
        Assert.Equal(DeviceControlSource.Firmware, runtime.GetDeviceState(keyboard.Key.Value)!.ControlSource);
        Assert.False(keyboard.SoftwareStreaming);
        source.Raise(3, 120);
        Assert.Equal(RunMode.FirmwareNative, runtime.GetStateSnapshot().RunMode);
        Assert.Equal(DeviceControlSource.Firmware, runtime.GetDeviceState(keyboard.Key.Value)!.ControlSource);
        Assert.False(keyboard.SoftwareStreaming);

        Assert.Contains(Snapshot(logs), l => l.Contains("全局热键：灯效开关"));
        await runtime.StopAsync();
        Assert.True(source.AllSubscriptionsDisposed);
        Assert.False(source.Disposed);
    }

    [Fact]
    public async Task Runtime_GlobalHotkeys_NextEffect_CyclesFallsBackAndSkipsWithoutVisibleLayer()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeGlobalHotkeySource();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [],
            GlobalBindings =
            [
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 121, Action = HotkeyAction.NextEffect },
            ],
        };
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs, null, hotkeys, source);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        var ids = runtime.Effects.Select(e => e.Id).ToArray();
        int startIndex = Array.IndexOf(ids, "wave");
        Assert.True(startIndex >= 0);
        var original = runtime.GetStateSnapshot().Layers[0];
        int stateDirty = 0;
        runtime.StateDirty += _ => Interlocked.Increment(ref stateDirty);

        for (int i = 1; i <= ids.Length; i++)
        {
            source.Raise(3, 121);
            var layer = runtime.GetStateSnapshot().Layers[0];
            Assert.Equal(ids[(startIndex + i) % ids.Length], layer.Effect);
            Assert.Equal(original.Params!.Count, layer.Params!.Count);
            foreach (var pair in original.Params!) Assert.Equal(pair.Value, layer.Params![pair.Key]);
            Assert.Equal(original.Opacity, layer.Opacity);
            Assert.Equal(original.Blend, layer.Blend);
        }
        Assert.Equal(ids.Length, Volatile.Read(ref stateDirty));
        Assert.Contains(Snapshot(logs), l => l.Contains("全局热键：切换灯效"));

        var unknown = runtime.GetStateSnapshot();
        unknown.Layers[0].Effect = "does-not-exist";
        runtime.ApplyState(unknown);
        source.Raise(3, 121);
        Assert.Equal(ids[0], runtime.GetStateSnapshot().Layers[0].Effect);

        var hidden = runtime.GetStateSnapshot();
        hidden.Layers[0].Visible = false;
        runtime.ApplyState(hidden);
        int dirtyBefore = Volatile.Read(ref stateDirty);
        source.Raise(3, 121);
        Assert.Equal(ids[0], runtime.GetStateSnapshot().Layers[0].Effect);
        Assert.False(runtime.GetStateSnapshot().Layers[0].Visible);
        Assert.Equal(dirtyBefore, Volatile.Read(ref stateDirty));
        Assert.Contains(Snapshot(logs), l => l.Contains("无可见图层"));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_GlobalHotkeys_RestoreSoftware_RestoresFromAllRunModesAndKeepsLayers()
    {
        using var marker = new TempMarkerScope();
        var (keyboard, _) = CreateFirmwareDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeGlobalHotkeySource();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [],
            GlobalBindings =
            [
                new GlobalHotkeyBinding { Modifiers = 6, VirtualKey = 117, Action = HotkeyAction.RestoreSoftware },
            ],
        };
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs, null, hotkeys, source);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        await Task.Delay(150);
        var expected = runtime.GetStateSnapshot();

        source.Raise(6, 117);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.True(keyboard.SoftwareStreaming);
        AssertLayersEqual(expected, runtime.GetStateSnapshot());
        Assert.Contains(Snapshot(logs), l => l.Contains("全局热键：restoreSoftware") && l.Contains("Active→Active"));

        var idle = runtime.GetStateSnapshot();
        idle.RunMode = RunMode.Idle;
        runtime.ApplyState(idle);
        Assert.True(keyboard.SoftwareStreaming);
        source.Raise(6, 117);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        AssertLayersEqual(expected, runtime.GetStateSnapshot());
        Assert.Contains(Snapshot(logs), l => l.Contains("restoreSoftware") && l.Contains("Idle→Active"));

        var native = runtime.GetStateSnapshot();
        native.RunMode = RunMode.FirmwareNative;
        runtime.ApplyState(native);
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Equal(DeviceControlSource.Firmware, runtime.GetDeviceState(keyboard.Key.Value)!.ControlSource);
        source.Raise(6, 117);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.Equal(DeviceControlSource.Software, runtime.GetDeviceState(keyboard.Key.Value)!.ControlSource);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        AssertLayersEqual(expected, runtime.GetStateSnapshot());
        Assert.Contains(Snapshot(logs), l => l.Contains("restoreSoftware") && l.Contains("Active→Active"));
        await runtime.StopAsync();
        Assert.True(source.AllSubscriptionsDisposed);
    }

    [Fact]
    public async Task Runtime_GlobalHotkeys_RestoreAndNextEffect_RestoresAndCyclesEffect()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeGlobalHotkeySource();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [],
            GlobalBindings =
            [
                new GlobalHotkeyBinding { Modifiers = 6, VirtualKey = 118, Action = HotkeyAction.RestoreAndNextEffect },
            ],
        };
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs, null, hotkeys, source);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        var ids = runtime.Effects.Select(e => e.Id).ToArray();
        int startIndex = Array.IndexOf(ids, "wave");
        Assert.True(startIndex >= 0);
        var original = runtime.GetStateSnapshot().Layers[0];

        var idle = runtime.GetStateSnapshot();
        idle.RunMode = RunMode.Idle;
        runtime.ApplyState(idle);
        Assert.True(keyboard.SoftwareStreaming);
        source.Raise(6, 118);
        int currentIndex = (startIndex + 1) % ids.Length;
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.Equal(ids[currentIndex], runtime.GetStateSnapshot().Layers[0].Effect);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        var restoredLayer = runtime.GetStateSnapshot().Layers[0];
        Assert.Equal(original.Params!.Count, restoredLayer.Params!.Count);
        foreach (var pair in original.Params!) Assert.Equal(pair.Value, restoredLayer.Params![pair.Key]);
        Assert.Equal(original.Opacity, restoredLayer.Opacity);
        Assert.Equal(original.Blend, restoredLayer.Blend);
        Assert.Contains(Snapshot(logs), l => l.Contains("全局热键：restoreAndNextEffect") && l.Contains("Idle→Active") && l.Contains("灯效 wave→"));

        for (int i = 1; i < ids.Length; i++)
        {
            source.Raise(6, 118);
            currentIndex = (currentIndex + 1) % ids.Length;
            Assert.Equal(ids[currentIndex], runtime.GetStateSnapshot().Layers[0].Effect);
        }
        Assert.Equal(ids[startIndex], runtime.GetStateSnapshot().Layers[0].Effect);

        var unknown = runtime.GetStateSnapshot();
        unknown.Layers[0].Effect = "does-not-exist";
        runtime.ApplyState(unknown);
        source.Raise(6, 118);
        Assert.Equal(ids[0], runtime.GetStateSnapshot().Layers[0].Effect);

        var hidden = runtime.GetStateSnapshot();
        hidden.RunMode = RunMode.Idle;
        hidden.Layers[0].Visible = false;
        runtime.ApplyState(hidden);
        source.Raise(6, 118);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.Equal(ids[0], runtime.GetStateSnapshot().Layers[0].Effect);
        Assert.False(runtime.GetStateSnapshot().Layers[0].Visible);
        Assert.Contains(Snapshot(logs), l => l.Contains("全局热键：restoreAndNextEffect") && l.Contains("无可见图层"));
        await runtime.StopAsync();
        Assert.True(source.AllSubscriptionsDisposed);
    }

    [Fact]
    public async Task Runtime_AcpiRestoreSoftware_RestoresFromAllRunModesAndKeepsLayers()
    {
        using var marker = new TempMarkerScope();
        var (keyboard, _) = CreateFirmwareDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeAcpiKeyEventSource();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [new HotkeyBinding { Code = 190, Action = HotkeyAction.RestoreSoftware }],
            GlobalBindings = [],
        };
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs, source, hotkeys);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        await Task.Delay(150);
        var expected = runtime.GetStateSnapshot();

        int mark = keyboard.ReenterCalls;
        source.Raise(190);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Equal(mark + 1, keyboard.ReenterCalls);
        AssertLayersEqual(expected, runtime.GetStateSnapshot());
        Assert.Contains(Snapshot(logs), l => l.Contains("ACPI 热键 190") && l.Contains("restoreSoftware") && l.Contains("Active→Active"));

        var idle = runtime.GetStateSnapshot();
        idle.RunMode = RunMode.Idle;
        runtime.ApplyState(idle);
        Assert.True(keyboard.SoftwareStreaming);
        source.Raise(190);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        AssertLayersEqual(expected, runtime.GetStateSnapshot());
        Assert.Contains(Snapshot(logs), l => l.Contains("restoreSoftware") && l.Contains("Idle→Active"));

        var native = runtime.GetStateSnapshot();
        native.RunMode = RunMode.FirmwareNative;
        runtime.ApplyState(native);
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Equal(DeviceControlSource.Firmware, runtime.GetDeviceState(keyboard.Key.Value)!.ControlSource);
        source.Raise(190);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.Equal(DeviceControlSource.Software, runtime.GetDeviceState(keyboard.Key.Value)!.ControlSource);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        AssertLayersEqual(expected, runtime.GetStateSnapshot());
        Assert.Contains(Snapshot(logs), l => l.Contains("restoreSoftware") && l.Contains("Active→Active"));
        await runtime.StopAsync();
        Assert.True(source.AllSubscriptionsDisposed);
    }

    [Fact]
    public async Task Runtime_AcpiRestoreAndNextEffect_CyclesFallsBackAndSkipsWithoutVisibleLayer()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeAcpiKeyEventSource();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [new HotkeyBinding { Code = 191, Action = HotkeyAction.RestoreAndNextEffect }],
            GlobalBindings = [],
        };
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs, source, hotkeys);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        var ids = runtime.Effects.Select(e => e.Id).ToArray();
        int startIndex = Array.IndexOf(ids, "wave");
        Assert.True(startIndex >= 0);
        var original = runtime.GetStateSnapshot();

        var idle = runtime.GetStateSnapshot();
        idle.RunMode = RunMode.Idle;
        runtime.ApplyState(idle);
        Assert.True(keyboard.SoftwareStreaming);
        source.Raise(191);
        int currentIndex = (startIndex + 1) % ids.Length;
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.Equal(ids[currentIndex], runtime.GetStateSnapshot().Layers[0].Effect);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        var restoredLayer = runtime.GetStateSnapshot().Layers[0];
        Assert.Equal(original.Layers[0].Params!.Count, restoredLayer.Params!.Count);
        foreach (var pair in original.Layers[0].Params!) Assert.Equal(pair.Value, restoredLayer.Params![pair.Key]);
        Assert.Equal(original.Layers[0].Opacity, restoredLayer.Opacity);
        Assert.Equal(original.Layers[0].Blend, restoredLayer.Blend);
        Assert.Contains(Snapshot(logs), l => l.Contains("ACPI 热键 191") && l.Contains("restoreAndNextEffect") && l.Contains("Idle→Active") && l.Contains("灯效 wave→"));

        for (int i = 1; i < ids.Length; i++)
        {
            source.Raise(191);
            currentIndex = (currentIndex + 1) % ids.Length;
            Assert.Equal(ids[currentIndex], runtime.GetStateSnapshot().Layers[0].Effect);
        }
        Assert.Equal(ids[startIndex], runtime.GetStateSnapshot().Layers[0].Effect);

        var unknown = runtime.GetStateSnapshot();
        unknown.Layers[0].Effect = "does-not-exist";
        runtime.ApplyState(unknown);
        source.Raise(191);
        Assert.Equal(ids[0], runtime.GetStateSnapshot().Layers[0].Effect);

        var hidden = runtime.GetStateSnapshot();
        hidden.Layers[0].Visible = false;
        runtime.ApplyState(hidden);
        source.Raise(191);
        Assert.Equal(ids[0], runtime.GetStateSnapshot().Layers[0].Effect);
        Assert.False(runtime.GetStateSnapshot().Layers[0].Visible);
        Assert.Contains(Snapshot(logs), l => l.Contains("ACPI 热键 191") && l.Contains("无可见图层"));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_AcpiRestoreAndNextEffect_MatchesGlobalNextEffectSequence()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var events = new List<bool>();
        var logs = new List<string>();
        var acpi = new FakeAcpiKeyEventSource();
        var global = new FakeGlobalHotkeySource();
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [new HotkeyBinding { Code = 191, Action = HotkeyAction.RestoreAndNextEffect }],
            GlobalBindings = [new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 121, Action = HotkeyAction.NextEffect }],
        };
        await using var runtime = CreateRuntime(keyboard, () => false, events, logs, acpi, hotkeys, global);
        runtime.Start();
        var ids = runtime.Effects.Select(e => e.Id).ToArray();
        int startIndex = Array.IndexOf(ids, "wave");
        Assert.True(startIndex >= 0);

        var globalSequence = new List<string>();
        for (int i = 0; i < ids.Length; i++)
        {
            global.Raise(3, 121);
            globalSequence.Add(runtime.GetStateSnapshot().Layers[0].Effect);
        }
        var restore = runtime.GetStateSnapshot();
        restore.Layers[0].Effect = "wave";
        runtime.ApplyState(restore);
        var acpiSequence = new List<string>();
        for (int i = 0; i < ids.Length; i++)
        {
            acpi.Raise(191);
            acpiSequence.Add(runtime.GetStateSnapshot().Layers[0].Effect);
        }
        Assert.Equal(globalSequence, acpiSequence);
        Assert.Equal(ids[(startIndex + 1) % ids.Length], acpiSequence[0]);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_GlobalHotkeys_ReconfigureConflictAndOwnership()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeGlobalHotkeySource();
        source.Rejected.Add((3, 122));
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [],
            GlobalBindings =
            [
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 120, Action = HotkeyAction.ToggleLighting },
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 122, Action = HotkeyAction.NextEffect },
            ],
        };
        await using var runtime = CreateRuntime(keyboard, () => false, events, logs, null, hotkeys, source);
        runtime.Start();
        Assert.Equal(1, source.StartCount);
        Assert.Equal(2, source.AttemptedKeys.Length);
        Assert.Contains((3, 120), source.ActiveKeys);
        Assert.DoesNotContain((3, 122), source.ActiveKeys);
        Assert.Contains(Snapshot(logs), l => l.Contains("全局热键已注册"));
        Assert.Contains(Snapshot(logs), l => l.Contains("全局热键注册失败，已跳过"));

        await runtime.ApplyHotkeysAsync(new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [],
            GlobalBindings =
            [
                new GlobalHotkeyBinding { Modifiers = 2, VirtualKey = 77, Action = HotkeyAction.NextEffect },
            ],
        });
        Assert.Equal(2, source.StartCount);
        Assert.Equal(new[] { (2, 77) }, source.ActiveKeys);
        Assert.False(source.Disposed);
        source.Raise(3, 120);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        source.Raise(2, 77);
        Assert.NotEqual("wave", runtime.GetStateSnapshot().Layers[0].Effect);

        await runtime.ApplyHotkeysAsync(new HotkeyConfig
        {
            Enabled = false,
            BrightnessStepPercent = 25,
            Bindings = [],
            GlobalBindings =
            [
                new GlobalHotkeyBinding { Modifiers = 2, VirtualKey = 77, Action = HotkeyAction.NextEffect },
            ],
        });
        Assert.Empty(source.ActiveKeys);
        Assert.Equal(2, source.StartCount);
        await runtime.StopAsync();
        Assert.True(source.AllSubscriptionsDisposed);
        Assert.False(source.Disposed);

        await using (var empty = CreateRuntime(keyboard, () => false, events, logs, null,
            new HotkeyConfig { Enabled = true, BrightnessStepPercent = 25, Bindings = [], GlobalBindings = [] }))
        {
            empty.Start();
            Assert.Null(empty.OwnedGlobalHotkeySource);
            Assert.Null(empty.OwnedKeySource);
            await empty.StopAsync();
            Assert.Null(empty.OwnedGlobalHotkeySource);
        }
    }

    [Fact]
    public void HotkeyConfig_NormalizeSeparatesAcpiAndGlobalBindings()
    {
        var config = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 10,
            Bindings =
            [
                new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown },
                new HotkeyBinding { Code = 178, Action = HotkeyAction.ToggleLighting },
                new HotkeyBinding { Code = 179, Action = HotkeyAction.BrightnessUp },
                new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessUp },
                new HotkeyBinding { Code = 65536, Action = HotkeyAction.BrightnessUp },
            ],
            GlobalBindings =
            [
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 76, Action = HotkeyAction.ToggleLighting },
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 76, Action = HotkeyAction.NextEffect },
                new GlobalHotkeyBinding { Modifiers = 0, VirtualKey = 77, Action = HotkeyAction.ToggleLighting },
                new GlobalHotkeyBinding { Modifiers = 16, VirtualKey = 78, Action = HotkeyAction.NextEffect },
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 0, Action = HotkeyAction.NextEffect },
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 255, Action = HotkeyAction.NextEffect },
                new GlobalHotkeyBinding { Modifiers = 5, VirtualKey = 75, Action = HotkeyAction.BrightnessDown },
                new GlobalHotkeyBinding { Modifiers = 2, VirtualKey = 77, Action = HotkeyAction.NextEffect },
            ],
        };
        var normalized = config.Normalize();
        Assert.Equal([177, 179], normalized.Bindings!.Select(b => b.Code).ToArray());
        Assert.Equal([HotkeyAction.BrightnessDown, HotkeyAction.BrightnessUp], normalized.Bindings!.Select(b => b.Action).ToArray());
        Assert.Equal(2, normalized.GlobalBindings!.Count);
        Assert.Equal((3, 76, HotkeyAction.ToggleLighting), (normalized.GlobalBindings[0].Modifiers, normalized.GlobalBindings[0].VirtualKey, normalized.GlobalBindings[0].Action));
        Assert.Equal((2, 77, HotkeyAction.NextEffect), (normalized.GlobalBindings[1].Modifiers, normalized.GlobalBindings[1].VirtualKey, normalized.GlobalBindings[1].Action));
        Assert.Empty(HotkeyConfig.CreateDefault().GlobalBindings!);
        Assert.Empty(HotkeyConfig.CreateDefault().Bindings!);
    }

    [Fact]
    public void HotkeyConfigJson_GlobalBindings_RoundTripsAndOldConfigDefaultsEmpty()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-global-hotkey-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var state = DefaultState.Create();
            var hotkeys = new HotkeyConfig
            {
                Enabled = true,
                BrightnessStepPercent = 25,
                Bindings = [new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown }],
                GlobalBindings =
                [
                    new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 120, Action = HotkeyAction.ToggleLighting },
                    new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 121, Action = HotkeyAction.NextEffect },
                    new GlobalHotkeyBinding { Modifiers = 6, VirtualKey = 117, Action = HotkeyAction.RestoreSoftware },
                    new GlobalHotkeyBinding { Modifiers = 6, VirtualKey = 118, Action = HotkeyAction.RestoreAndNextEffect },
                ],
            };
            string path = Path.Combine(dir, "state.json");
            File.WriteAllText(path, HotkeyConfigJson.SerializeStateDocument(DeviceDocument(state, TestLayouts.Generic()), hotkeys));
            string raw = File.ReadAllText(path);
            Assert.Contains("\"globalBindings\"", raw);
            Assert.Contains("\"toggleLighting\"", raw);
            Assert.Contains("\"nextEffect\"", raw);
            Assert.Contains("\"restoreSoftware\"", raw);
            Assert.Contains("\"restoreAndNextEffect\"", raw);

            var loaded = HotkeyConfigJson.ReadFromStateFile(path);
            Assert.Equal(4, loaded.GlobalBindings!.Count);
            Assert.Equal((3, 120, HotkeyAction.ToggleLighting), (loaded.GlobalBindings[0].Modifiers, loaded.GlobalBindings[0].VirtualKey, loaded.GlobalBindings[0].Action));
            Assert.Equal((3, 121, HotkeyAction.NextEffect), (loaded.GlobalBindings[1].Modifiers, loaded.GlobalBindings[1].VirtualKey, loaded.GlobalBindings[1].Action));
            Assert.Equal((6, 117, HotkeyAction.RestoreSoftware), (loaded.GlobalBindings[2].Modifiers, loaded.GlobalBindings[2].VirtualKey, loaded.GlobalBindings[2].Action));
            Assert.Equal((6, 118, HotkeyAction.RestoreAndNextEffect), (loaded.GlobalBindings[3].Modifiers, loaded.GlobalBindings[3].VirtualKey, loaded.GlobalBindings[3].Action));

            string legacy = Path.Combine(dir, "legacy.json");
            File.WriteAllText(legacy, "{\"hotkeys\":{\"enabled\":true,\"brightnessStepPercent\":25,\"bindings\":[{\"code\":177,\"action\":\"brightnessDown\"}]}}");
            var old = HotkeyConfigJson.ReadFromStateFile(legacy);
            Assert.Single(old.Bindings!);
            Assert.NotNull(old.GlobalBindings);
            Assert.Empty(old.GlobalBindings!);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void HotkeyConfig_NormalizeAllowsRestoreActionsInAcpiAndGlobalBindings()
    {
        var config = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings =
            [
                new HotkeyBinding { Code = 190, Action = HotkeyAction.RestoreSoftware },
                new HotkeyBinding { Code = 191, Action = HotkeyAction.RestoreAndNextEffect },
                new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown },
                new HotkeyBinding { Code = 178, Action = HotkeyAction.BrightnessUp },
                new HotkeyBinding { Code = 192, Action = HotkeyAction.ToggleLighting },
                new HotkeyBinding { Code = 193, Action = HotkeyAction.NextEffect },
                new HotkeyBinding { Code = 190, Action = HotkeyAction.BrightnessUp },
                new HotkeyBinding { Code = 194, Action = HotkeyAction.RestoreSoftware },
                new HotkeyBinding { Code = 194, Action = HotkeyAction.RestoreAndNextEffect },
            ],
            GlobalBindings =
            [
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 120, Action = HotkeyAction.ToggleLighting },
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 121, Action = HotkeyAction.NextEffect },
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 122, Action = HotkeyAction.RestoreSoftware },
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 123, Action = HotkeyAction.RestoreAndNextEffect },
                new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 120, Action = HotkeyAction.NextEffect },
            ],
        };
        var normalized = config.Normalize();
        Assert.Equal([190, 191, 177, 178, 194], normalized.Bindings!.Select(b => b.Code).ToArray());
        Assert.Equal(
            [HotkeyAction.RestoreSoftware, HotkeyAction.RestoreAndNextEffect, HotkeyAction.BrightnessDown, HotkeyAction.BrightnessUp, HotkeyAction.RestoreSoftware],
            normalized.Bindings!.Select(b => b.Action).ToArray());
        Assert.Equal(4, normalized.GlobalBindings!.Count);
        Assert.Equal((3, 120, HotkeyAction.ToggleLighting), (normalized.GlobalBindings[0].Modifiers, normalized.GlobalBindings[0].VirtualKey, normalized.GlobalBindings[0].Action));
        Assert.Equal((3, 121, HotkeyAction.NextEffect), (normalized.GlobalBindings[1].Modifiers, normalized.GlobalBindings[1].VirtualKey, normalized.GlobalBindings[1].Action));
        Assert.Equal((3, 122, HotkeyAction.RestoreSoftware), (normalized.GlobalBindings[2].Modifiers, normalized.GlobalBindings[2].VirtualKey, normalized.GlobalBindings[2].Action));
        Assert.Equal((3, 123, HotkeyAction.RestoreAndNextEffect), (normalized.GlobalBindings[3].Modifiers, normalized.GlobalBindings[3].VirtualKey, normalized.GlobalBindings[3].Action));
        Assert.Empty(HotkeyConfig.CreateDefault().Bindings!);
    }

    [Fact]
    public void HotkeyConfigJson_AcpiRestoreActions_RoundTripInCamelCase()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-restore-hotkey-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var hotkeys = new HotkeyConfig
            {
                Enabled = true,
                BrightnessStepPercent = 25,
                Bindings =
                [
                    new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown },
                    new HotkeyBinding { Code = 190, Action = HotkeyAction.RestoreSoftware },
                    new HotkeyBinding { Code = 191, Action = HotkeyAction.RestoreAndNextEffect },
                ],
                GlobalBindings = [],
            };
            string path = Path.Combine(dir, "state.json");
            File.WriteAllText(path, HotkeyConfigJson.SerializeStateDocument(DeviceDocument(DefaultState.Create(), TestLayouts.Generic()), hotkeys));
            string raw = File.ReadAllText(path);
            Assert.Contains("\"restoreSoftware\"", raw);
            Assert.Contains("\"restoreAndNextEffect\"", raw);
            var loaded = HotkeyConfigJson.ReadFromStateFile(path);
            Assert.Equal(3, loaded.Bindings!.Count);
            Assert.Equal(
                [190, 191],
                loaded.Bindings!.Where(b => b.Code >= 190).Select(b => b.Code).ToArray());
            Assert.Equal(
                [HotkeyAction.RestoreSoftware, HotkeyAction.RestoreAndNextEffect],
                loaded.Bindings!.Where(b => b.Code >= 190).Select(b => b.Action).ToArray());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Server_ParseHotkeyConfigRequest_PreservesGlobalBindingsWhenFieldAbsent()
    {
        var current = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings = [new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown }],
            GlobalBindings = [new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 120, Action = HotkeyAction.ToggleLighting }],
        };

        byte[] body = Encoding.UTF8.GetBytes("{\"enabled\":true,\"brightnessStepPercent\":10,\"bindings\":[{\"code\":200,\"action\":\"brightnessDown\"}]}");
        var parsed = TopLapRgbServer.ParseHotkeyConfigRequest(body, current)!;
        Assert.Equal(10, parsed.BrightnessStepPercent);
        Assert.Single(parsed.Bindings!);
        Assert.Equal(200, parsed.Bindings![0].Code);
        Assert.Single(parsed.GlobalBindings!);
        Assert.Equal((3, 120, HotkeyAction.ToggleLighting), (parsed.GlobalBindings![0].Modifiers, parsed.GlobalBindings[0].VirtualKey, parsed.GlobalBindings[0].Action));

        byte[] clearedBody = Encoding.UTF8.GetBytes("{\"enabled\":true,\"brightnessStepPercent\":10,\"bindings\":[],\"globalBindings\":[]}");
        var cleared = TopLapRgbServer.ParseHotkeyConfigRequest(clearedBody, current)!;
        Assert.NotNull(cleared.GlobalBindings);
        Assert.Empty(cleared.GlobalBindings!);

        byte[] upperBody = Encoding.UTF8.GetBytes("{\"enabled\":true,\"brightnessStepPercent\":10,\"GlobalBindings\":[{\"Modifiers\":2,\"VirtualKey\":77,\"Action\":\"nextEffect\"}]}");
        var fromUpper = TopLapRgbServer.ParseHotkeyConfigRequest(upperBody, current)!;
        Assert.Single(fromUpper.GlobalBindings!);
        Assert.Equal((2, 77, HotkeyAction.NextEffect), (fromUpper.GlobalBindings![0].Modifiers, fromUpper.GlobalBindings[0].VirtualKey, fromUpper.GlobalBindings[0].Action));

        Assert.ThrowsAny<JsonException>(() => TopLapRgbServer.ParseHotkeyConfigRequest(Encoding.UTF8.GetBytes("{not json"), current));
        Assert.ThrowsAny<JsonException>(() => TopLapRgbServer.ParseHotkeyConfigRequest(Encoding.UTF8.GetBytes("{\"enabled\":true,\"bindings\":[{\"code\":1,\"action\":\"explode\"}]}"), current));
        Assert.Null(TopLapRgbServer.ParseHotkeyConfigRequest(Encoding.UTF8.GetBytes("null"), current));
    }

    [Fact]
    public void NextBrightnessPercent_HandlesStepAndBounds()
    {
        Assert.Equal(75, TopLapRgbRuntime.NextBrightnessPercent(100, HotkeyAction.BrightnessDown, 25));
        Assert.Equal(50, TopLapRgbRuntime.NextBrightnessPercent(75, HotkeyAction.BrightnessDown, 25));
        Assert.Equal(25, TopLapRgbRuntime.NextBrightnessPercent(42, HotkeyAction.BrightnessDown, 25));
        Assert.Equal(0, TopLapRgbRuntime.NextBrightnessPercent(25, HotkeyAction.BrightnessDown, 25));
        Assert.Equal(0, TopLapRgbRuntime.NextBrightnessPercent(0, HotkeyAction.BrightnessDown, 25));
        Assert.Equal(25, TopLapRgbRuntime.NextBrightnessPercent(0, HotkeyAction.BrightnessUp, 25));
        Assert.Equal(50, TopLapRgbRuntime.NextBrightnessPercent(25, HotkeyAction.BrightnessUp, 25));
        Assert.Equal(50, TopLapRgbRuntime.NextBrightnessPercent(42, HotkeyAction.BrightnessUp, 25));
        Assert.Equal(100, TopLapRgbRuntime.NextBrightnessPercent(75, HotkeyAction.BrightnessUp, 25));
        Assert.Equal(100, TopLapRgbRuntime.NextBrightnessPercent(100, HotkeyAction.BrightnessUp, 25));
        Assert.Equal(90, TopLapRgbRuntime.NextBrightnessPercent(100, HotkeyAction.BrightnessDown, 10));
        Assert.Equal(90, TopLapRgbRuntime.NextBrightnessPercent(95, HotkeyAction.BrightnessDown, 10));
        Assert.Equal(100, TopLapRgbRuntime.NextBrightnessPercent(95, HotkeyAction.BrightnessUp, 10));
        Assert.Equal(75, TopLapRgbRuntime.NextBrightnessPercent(100, HotkeyAction.BrightnessDown, 0));
        Assert.Equal(75, TopLapRgbRuntime.NextBrightnessPercent(100, HotkeyAction.BrightnessDown, 250));
    }

    [Fact]
    public void NextCycleBrightnessPercent_CyclesBackToZero()
    {
        Assert.True(TopLapRgbRuntime.IsBrightnessCycleKey(185));
        Assert.False(TopLapRgbRuntime.IsBrightnessCycleKey(178));
        Assert.Equal(25, TopLapRgbRuntime.NextCycleBrightnessPercent(0, 25));
        Assert.Equal(50, TopLapRgbRuntime.NextCycleBrightnessPercent(25, 25));
        Assert.Equal(75, TopLapRgbRuntime.NextCycleBrightnessPercent(50, 25));
        Assert.Equal(100, TopLapRgbRuntime.NextCycleBrightnessPercent(75, 25));
        Assert.Equal(0, TopLapRgbRuntime.NextCycleBrightnessPercent(100, 25));
        Assert.Equal(50, TopLapRgbRuntime.NextCycleBrightnessPercent(30, 25));
        Assert.Equal(100, TopLapRgbRuntime.NextCycleBrightnessPercent(80, 20));
    }

    [Fact]
    public async Task Runtime_CycleBrightnessKey_DefaultBindingStepsMasterBrightnessAndWraps()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var logs = new List<string>();
        var source = new FakeAcpiKeyEventSource();
        var layout = TestLayouts.Generic();
        var state = DefaultState.Create();
        state.RunMode = RunMode.ActiveSoftware;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, keyboard),
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
            AcpiKeys = [177, 178, 185],
            AcpiKeyEvents = source,
            Hotkeys = new HotkeyConfig { Enabled = true, BrightnessStepPercent = 25, Bindings = [] },
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
        runtime.Start();
        Assert.Equal([177, 178, 185], source.SubscribedCodes.OrderBy(c => c).ToArray());
        Assert.Equal([177, 178, 185], runtime.GetHotkeys().Bindings!.Select(b => b.Code).ToArray());

        source.Raise(185);
        Assert.Equal(0.0, runtime.GetStateSnapshot().Brightness, 6);
        source.Raise(185);
        Assert.Equal(0.25, runtime.GetStateSnapshot().Brightness, 6);
        source.Raise(185);
        Assert.Equal(0.5, runtime.GetStateSnapshot().Brightness, 6);
        source.Raise(185);
        Assert.Equal(0.75, runtime.GetStateSnapshot().Brightness, 6);
        source.Raise(185);
        Assert.Equal(1.0, runtime.GetStateSnapshot().Brightness, 6);
        await runtime.StopAsync();
    }

    [Fact]
    public void HotkeyConfig_NormalizeClampsStepAndDeduplicatesBindings()
    {
        var config = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 0,
            Bindings =
            [
                new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown },
                new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessUp },
                new HotkeyBinding { Code = -1, Action = HotkeyAction.BrightnessUp },
            ],
        };
        var normalized = config.Normalize();
        Assert.Equal(25, normalized.BrightnessStepPercent);
        Assert.Single(normalized.Bindings!);
        Assert.Equal(HotkeyAction.BrightnessDown, normalized.Bindings![0].Action);
    }

    [Fact]
    public void HotkeyConfigJson_MissingNodeOrBadJson_FallsBackToDefault()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-hotkey-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            int[] defaultCodes = [];
            var logs = new List<string>();
            var fromMissing = HotkeyConfigJson.ReadFromStateFile(Path.Combine(dir, "missing.json"), logs.Add);
            Assert.Equal(defaultCodes, fromMissing.Bindings!.Select(b => b.Code).ToArray());
            Assert.Equal(25, fromMissing.BrightnessStepPercent);
            Assert.NotEmpty(logs);

            string bad = Path.Combine(dir, "bad.json");
            File.WriteAllText(bad, "{not json");
            logs.Clear();
            var fromBad = HotkeyConfigJson.ReadFromStateFile(bad, logs.Add);
            Assert.Equal(defaultCodes, fromBad.Bindings!.Select(b => b.Code).ToArray());
            Assert.NotEmpty(logs);

            string noNode = Path.Combine(dir, "nonode.json");
            File.WriteAllText(noNode, "{\"layoutId\":\"x\",\"state\":{}}");
            logs.Clear();
            var fromNoNode = HotkeyConfigJson.ReadFromStateFile(noNode, logs.Add);
            Assert.Equal(defaultCodes, fromNoNode.Bindings!.Select(b => b.Code).ToArray());
            Assert.NotEmpty(logs);

            string badNode = Path.Combine(dir, "badnode.json");
            File.WriteAllText(badNode, "{\"hotkeys\":{\"enabled\":true,\"brightnessStepPercent\":25,\"bindings\":[{\"code\":177,\"action\":\"explode\"}]}}");
            logs.Clear();
            var fromBadNode = HotkeyConfigJson.ReadFromStateFile(badNode, logs.Add);
            Assert.Equal(defaultCodes, fromBadNode.Bindings!.Select(b => b.Code).ToArray());
            Assert.NotEmpty(logs);

            string custom = Path.Combine(dir, "custom.json");
            File.WriteAllText(custom, "{\"hotkeys\":{\"enabled\":false,\"brightnessStepPercent\":50,\"bindings\":[{\"code\":300,\"action\":\"brightnessDown\"}]}}");
            var parsed = HotkeyConfigJson.ReadFromStateFile(custom, logs.Add);
            Assert.False(parsed.Enabled);
            Assert.Equal(50, parsed.BrightnessStepPercent);
            Assert.Single(parsed.Bindings!);
            Assert.Equal(300, parsed.Bindings![0].Code);
            Assert.Equal(HotkeyAction.BrightnessDown, parsed.Bindings[0].Action);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void HotkeyConfigJson_ReadStateDocument_AddsDefaultForAttachedNonBlankKeys()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-claim-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "state.json");
            var state = DefaultState.Create();
            File.WriteAllText(path, HotkeyConfigJson.SerializeStateDocument(DeviceDocument(state, TestLayouts.Generic()), HotkeyConfig.CreateDefault()));

            var loaded = HotkeyConfigJson.ReadStateDocument(path, attachedDeviceKeys: ["hid:AAAA:BBBB:FF00:0", "hid:CCCC:DDDD:FF00:0", " "]);

            Assert.True(loaded.Devices.ContainsKey("hid:AAAA:BBBB:FF00:0"));
            Assert.True(loaded.Devices.ContainsKey("hid:CCCC:DDDD:FF00:0"));
            Assert.False(loaded.Devices.ContainsKey(" "));
            Assert.False(loaded.Devices.ContainsKey("default"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void HotkeyConfigJson_ReadStateDocument_RoundTripsAndFallsBack()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-state-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var state = DefaultState.Create();
            state.Brightness = 0.5;
            state.RunMode = RunMode.Idle;
            state.TargetFps = 24;
            var hotkeys = new HotkeyConfig
            {
                Enabled = false,
                BrightnessStepPercent = 10,
                Bindings = [new HotkeyBinding { Code = 200, Action = HotkeyAction.BrightnessUp }],
            };
            string path = Path.Combine(dir, "state.json");
            File.WriteAllText(path, HotkeyConfigJson.SerializeStateDocument(DeviceDocument(state, TestLayouts.Generic()), hotkeys));

            var loaded = HotkeyConfigJson.ReadStateDocument(path);
            Assert.Equal(AppLifecycle.Idle, loaded.Global.Lifecycle);
            var device = loaded.Devices["default"];
            Assert.Equal(24, device.TargetFps);
            Assert.Equal(DeviceControlSource.Software, device.ControlSource);
            Assert.Equal(0.5, device.Brightness, 6);
            Assert.Single(device.Layers);
            Assert.Equal("wave", device.Layers[0].Effect);
            var loadedHotkeys = HotkeyConfigJson.ReadFromStateFile(path);
            Assert.False(loadedHotkeys.Enabled);
            Assert.Equal(10, loadedHotkeys.BrightnessStepPercent);
            Assert.Equal(200, loadedHotkeys.Bindings![0].Code);

            var logs = new List<string>();
            var missing = HotkeyConfigJson.ReadStateDocument(Path.Combine(dir, "missing.json"), logs.Add);
            Assert.Equal(AppLifecycle.Active, missing.Global.Lifecycle);
            Assert.Empty(missing.Devices);
            var missingHotkeys = HotkeyConfigJson.ReadFromStateFile(Path.Combine(dir, "missing.json"), logs.Add);
            Assert.Empty(missingHotkeys.Bindings!);
            Assert.NotEmpty(logs);

            string bad = Path.Combine(dir, "bad.json");
            File.WriteAllText(bad, "{not json");
            logs.Clear();
            var fromBad = HotkeyConfigJson.ReadStateDocument(bad, logs.Add);
            Assert.Empty(fromBad.Devices);
            var fromBadHotkeys = HotkeyConfigJson.ReadFromStateFile(bad, logs.Add);
            Assert.Equal(25, fromBadHotkeys.BrightnessStepPercent);
            Assert.NotEmpty(logs);

            string noState = Path.Combine(dir, "nostate.json");
            File.WriteAllText(noState, "{\"layoutId\":\"generic\",\"hotkeys\":{\"enabled\":false,\"brightnessStepPercent\":50,\"bindings\":[{\"code\":300,\"action\":\"brightnessDown\"}]}}");
            logs.Clear();
            var fromNoState = HotkeyConfigJson.ReadStateDocument(noState, logs.Add);
            Assert.Empty(fromNoState.Devices);
            Assert.Equal(AppLifecycle.Active, fromNoState.Global.Lifecycle);
            var fromNoStateHotkeys = HotkeyConfigJson.ReadFromStateFile(noState, logs.Add);
            Assert.False(fromNoStateHotkeys.Enabled);
            Assert.Equal(50, fromNoStateHotkeys.BrightnessStepPercent);
            Assert.Equal(300, fromNoStateHotkeys.Bindings![0].Code);
            Assert.NotEmpty(logs);

            string badState = Path.Combine(dir, "badstate.json");
            File.WriteAllText(badState, "{\"state\":{\"brightness\":\"oops\"}}");
            logs.Clear();
            var fromBadState = HotkeyConfigJson.ReadStateDocument(badState, logs.Add);
            Assert.Empty(fromBadState.Devices);
            Assert.Equal(100, fromBadState.Global.MasterBrightness);
            var fromBadStateHotkeys = HotkeyConfigJson.ReadFromStateFile(badState, logs.Add);
            Assert.Empty(fromBadStateHotkeys.Bindings!);
            Assert.NotEmpty(logs);

            string stateOnly = Path.Combine(dir, "stateonly.json");
            File.WriteAllText(stateOnly, "{\"state\":{\"brightness\":0.75,\"runMode\":\"Idle\"}}");
            logs.Clear();
            var fromStateOnly = HotkeyConfigJson.ReadStateDocument(stateOnly, logs.Add);
            Assert.Empty(fromStateOnly.Devices);
            Assert.Equal(AppLifecycle.Active, fromStateOnly.Global.Lifecycle);
            Assert.Equal(25, HotkeyConfigJson.ReadFromStateFile(stateOnly, logs.Add).BrightnessStepPercent);
            Assert.NotEmpty(logs);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void StateDocument_LegacyV1FileFallsBackToDefault()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-v2-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "toplaprgb-state.json");
            File.WriteAllText(path, """
                {
                  "layoutId": "tongfang-gm5-ansi-85",
                  "state": {
                    "runMode": "Idle",
                    "brightness": 0.65,
                    "targetFps": 30,
                    "globalSpeedScale": 1.2,
                    "unknownFutureField": 123,
                    "layers": [
                      { "id": "l1", "effect": "static", "visible": true, "blend": "Normal", "opacity": 1 }
                    ]
                  },
                  "hotkeys": { "enabled": false, "brightnessStepPercent": 50, "bindings": [ { "code": 300, "action": "brightnessUp" } ] }
                }
                """);
            string[] keys = ["hid:048D:6006:FF03:1"];
            var logs = new List<string>();
            var loaded = HotkeyConfigJson.ReadStateDocument(path, logs.Add, keys);
            Assert.Contains(logs, line => line.Contains("过旧"));
            Assert.Equal(AppLifecycle.Active, loaded.Global.Lifecycle);
            Assert.Equal(1, loaded.Global.GlobalSpeedScale);
            Assert.Single(loaded.Devices);
            var device = loaded.Devices["hid:048D:6006:FF03:1"];
            Assert.Equal(15, device.TargetFps);
            Assert.Equal(DeviceControlSource.Software, device.ControlSource);
            Assert.Equal("", device.LayoutId);
            Assert.Equal(1, device.Brightness);
            var hotkeys = HotkeyConfigJson.ReadFromStateFile(path);
            Assert.False(hotkeys.Enabled);
            Assert.Equal(50, hotkeys.BrightnessStepPercent);
            Assert.Equal(HotkeyAction.BrightnessUp, hotkeys.Bindings![0].Action);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void StateDocumentV2_BadNodesFallBackAndHotkeyUpdatePreservesDevices()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-v2-bad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string bad = Path.Combine(dir, "bad.json");
            File.WriteAllText(bad, "{\"version\":2,\"global\":{\"lifecycle\":\"oops\"},\"devices\":{\"default\":{\"layers\":\"oops\"}}}");
            var logs = new List<string>();
            var fallback = HotkeyConfigJson.ReadStateDocument(bad, logs.Add);
            Assert.Equal(AppLifecycle.Active, fallback.Global.Lifecycle);
            Assert.Empty(fallback.Devices);
            Assert.NotEmpty(logs);

            string path = Path.Combine(dir, "keep.json");
            string keyboardKey = "hid:048D:6006:FF03:1";
            string lightKey = "ec:tongfang:lapkc71f:lightbar";
            var document = new LightingStateDocument();
            document.Devices[keyboardKey] = new DeviceLightingState
            {
                LayoutId = "tongfang-gm5-ansi-85",
                Brightness = 0.3,
                Layers = DefaultState.Create().Layers,
            };
            document.Devices[lightKey] = new DeviceLightingState
            {
                LayoutId = "tongfang-ec-lightbar-1",
                SyncMode = "linked",
                CoordRect = new CoordRect(0, 0.9f, 1, 0.1f),
                Brightness = 1,
                Layers = [],
            };
            var initial = new HotkeyConfig { Enabled = true, BrightnessStepPercent = 10, Bindings = [] };
            HotkeyConfigJson.WriteStateFile(path, document, initial);
            string before = File.ReadAllText(path);
            using (var doc = JsonDocument.Parse(before))
            {
                Assert.True(doc.RootElement.GetProperty("devices").TryGetProperty(keyboardKey, out _));
                Assert.True(doc.RootElement.GetProperty("devices").TryGetProperty(lightKey, out _));
            }

            var updated = new HotkeyConfig
            {
                Enabled = false,
                BrightnessStepPercent = 40,
                Bindings = [new HotkeyBinding { Code = 300, Action = HotkeyAction.BrightnessUp }],
            };
            HotkeyConfigJson.WriteHotkeysToStateFile(path, updated);
            Assert.False(File.Exists(path + ".tmp"));
            var reloaded = HotkeyConfigJson.ReadStateDocument(path, null, [keyboardKey, lightKey]);
            Assert.Equal(0.3, reloaded.Devices[keyboardKey].Brightness, 6);
            Assert.Equal("linked", reloaded.Devices[lightKey].SyncMode);
            Assert.Equal(0.1f, reloaded.Devices[lightKey].CoordRect.H);
            var reloadedHotkeys = HotkeyConfigJson.ReadFromStateFile(path);
            Assert.False(reloadedHotkeys.Enabled);
            Assert.Equal(40, reloadedHotkeys.BrightnessStepPercent);
            Assert.Equal(300, reloadedHotkeys.Bindings![0].Code);
            using (var doc = JsonDocument.Parse(File.ReadAllText(path)))
            {
                Assert.True(doc.RootElement.GetProperty("devices").TryGetProperty(keyboardKey, out _));
                Assert.True(doc.RootElement.GetProperty("devices").TryGetProperty(lightKey, out _));
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void StateDocumentSerialization_PreservesHotkeysAcrossStateUpdates()
    {
        var hotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 10,
            Bindings =
            [
                new HotkeyBinding { Code = 200, Action = HotkeyAction.BrightnessDown },
                new HotkeyBinding { Code = 201, Action = HotkeyAction.BrightnessUp },
            ],
        };
        var layout = TestLayouts.Generic();
        var state1 = DefaultState.Create();
        state1.Brightness = 0.5;
        var doc1 = DeviceDocument(state1, layout);
        doc1.Devices["default"].LayoutId = "tongfang-ansi-101";
        string first = HotkeyConfigJson.SerializeStateDocument(doc1, hotkeys);

        var state2 = DefaultState.Create();
        state2.Brightness = 0.9;
        var doc2 = DeviceDocument(state2, layout);
        doc2.Devices["default"].LayoutId = "tongfang-ansi-101";
        string second = HotkeyConfigJson.SerializeStateDocument(doc2, hotkeys);

        using var parsed1 = JsonDocument.Parse(first);
        using var parsed2 = JsonDocument.Parse(second);
        Assert.Equal(2, parsed1.RootElement.GetProperty("version").GetInt32());
        var global1 = parsed1.RootElement.GetProperty("global");
        var global2 = parsed2.RootElement.GetProperty("global");
        Assert.False(global2.TryGetProperty("brightness", out _));
        Assert.Equal("Active", global2.GetProperty("lifecycle").GetString());
        Assert.False(global2.TryGetProperty("runMode", out _));
        Assert.Equal(global1.GetProperty("hotkeys").GetRawText(), global2.GetProperty("hotkeys").GetRawText());
        var device1 = parsed1.RootElement.GetProperty("devices").GetProperty("default");
        var device2 = parsed2.RootElement.GetProperty("devices").GetProperty("default");
        Assert.Equal("Software", device2.GetProperty("controlSource").GetString());
        Assert.Equal(15, device2.GetProperty("targetFps").GetInt32());
        Assert.Equal(0.5, device1.GetProperty("brightness").GetDouble());
        Assert.Equal(0.9, device2.GetProperty("brightness").GetDouble());
        Assert.Equal("tongfang-ansi-101", device2.GetProperty("layoutId").GetString());
        Assert.Equal("independent", device2.GetProperty("syncMode").GetString());
        Assert.Single(device2.GetProperty("layers").EnumerateArray());

        var node = global2.GetProperty("hotkeys");
        Assert.Equal(10, node.GetProperty("brightnessStepPercent").GetInt32());
        Assert.Equal(200, node.GetProperty("bindings")[0].GetProperty("code").GetInt32());
        Assert.Equal("brightnessDown", node.GetProperty("bindings")[0].GetProperty("action").GetString());

        var readBack = HotkeyConfigJson.ReadHotkeysFromElement(parsed2.RootElement);
        Assert.Equal(10, readBack.BrightnessStepPercent);
        Assert.Equal(201, readBack.Bindings![1].Code);
        Assert.Equal(HotkeyAction.BrightnessUp, readBack.Bindings[1].Action);
    }

    [Fact]
    public async Task Runtime_ApplyState_PreservesReadOnlyFieldsAndClampsDeviceFps()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice { Capabilities = DeviceCapabilities.FourZone };
        var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(new LightingState { PowerEnv = PowerEnv.DC, HwCap = HwCapability.FourZone, LastUsedPort = 23456 }, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
        });
        await using (runtime)
        {
            var initialPower = runtime.GetStateSnapshot().PowerEnv;
            runtime.ApplyState(new LightingState
            {
                PowerEnv = PowerEnv.AC,
                HwCap = HwCapability.OneZone,
                TargetFps = 999,
                DcMaxFps = 999,
                DcBrightnessCap = 2,
                DcSpeedScale = 5,
                PreferredPort = 8080,
                OpenInAppWindow = false,
            });
            var snapshot = runtime.GetStateSnapshot();
            Assert.Equal(initialPower, snapshot.PowerEnv);
            Assert.Equal(HwCapability.FourZone, snapshot.HwCap);
            Assert.Equal(60, snapshot.TargetFps);
            Assert.Equal(30, snapshot.DcMaxFps);
            Assert.Equal(1, snapshot.DcBrightnessCap);
            Assert.Equal(2.0, snapshot.DcSpeedScale);
            Assert.Equal(8080, snapshot.PreferredPort);
            Assert.Equal(23456, snapshot.LastUsedPort);
            Assert.False(snapshot.OpenInAppWindow);

            runtime.ApplyState(new LightingState
            {
                PowerEnv = PowerEnv.AC,
                HwCap = HwCapability.OneZone,
                TargetFps = 0,
                DcMaxFps = 0,
                DcBrightnessCap = -1,
                DcSpeedScale = 0.01,
                PreferredPort = 80,
            });
            snapshot = runtime.GetStateSnapshot();
            Assert.Equal(initialPower, snapshot.PowerEnv);
            Assert.Equal(HwCapability.FourZone, snapshot.HwCap);
            Assert.Equal(15, snapshot.TargetFps);
            Assert.Equal(8, snapshot.DcMaxFps);
            Assert.Equal(0, snapshot.DcBrightnessCap);
            Assert.Equal(0.1, snapshot.DcSpeedScale);
            Assert.Equal(0, snapshot.PreferredPort);
        }
    }

    [Fact]
    public async Task Runtime_DeviceTargetFps_ClampedByCapabilitiesMaxFps()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice
        {
            Capabilities = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, MaxFps: 24),
        };
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
        });
        var state = runtime.GetDeviceState(device.Key.Value)!;
        state.TargetFps = 60;
        Assert.True(runtime.ApplyDeviceState(device.Key.Value, state));
        Assert.Equal(24, runtime.GetDeviceState(device.Key.Value)!.TargetFps);
        Assert.Equal(24, runtime.GetDeviceViews()[0].Capabilities.MaxFps);

        state = runtime.GetDeviceState(device.Key.Value)!;
        state.TargetFps = 0;
        Assert.True(runtime.ApplyDeviceState(device.Key.Value, state));
        Assert.Equal(15, runtime.GetDeviceState(device.Key.Value)!.TargetFps);

        state = runtime.GetDeviceState(device.Key.Value)!;
        state.TargetFps = 8;
        Assert.True(runtime.ApplyDeviceState(device.Key.Value, state));
        Assert.Equal(8, runtime.GetDeviceState(device.Key.Value)!.TargetFps);
    }

    [Fact]
    public async Task Server_StateIncludesUnadaptedDevices()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
            Token = "test-token",
            ServeEmbeddedUi = false,
            UnadaptedDevices = () => [new UnadaptedHidDevice("HID Keyboard", 0x1234, 0x5678)],
        });
        await server.StartAsync();
        using var http = new HttpClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, server.Url + "/api/state");
        req.Headers.Add("X-Token", "test-token");
        using var resp = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var item = Assert.Single(doc.RootElement.GetProperty("unadaptedDevices").EnumerateArray());
        Assert.Equal("HID Keyboard", item.GetProperty("name").GetString());
        Assert.Equal("1234", item.GetProperty("vendorId").GetString());
        Assert.Equal("5678", item.GetProperty("productId").GetString());
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_PostState_RemovedAndGlobalRejectsOversizedBody()
    {
        var layout = TestLayouts.Generic();
        var device = CreateDevice();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, device),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
        });
        await server.StartAsync();
        using var http = new HttpClient();

        using (var removedReq = new HttpRequestMessage(HttpMethod.Post, server.Url + "/api/state")
        {
            Content = new StringContent("{\"brightness\":0.5}", System.Text.Encoding.UTF8, "application/json"),
        })
        {
            removedReq.Headers.Add("X-Token", "test-token");
            using var removedResp = await http.SendAsync(removedReq);
            Assert.Equal(HttpStatusCode.NotFound, removedResp.StatusCode);
        }

        string url = server.Url + "/api/state/global";
        using var okReq = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent("{\"masterBrightness\":40}", System.Text.Encoding.UTF8, "application/json"),
        };
        okReq.Headers.Add("X-Token", "test-token");
        using var okResp = await http.SendAsync(okReq);
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        Assert.Equal(40, server.Runtime.GetGlobalStateSnapshot().MasterBrightness);

        using var bigReq = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(new string(' ', 256 * 1024 + 1), System.Text.Encoding.UTF8, "application/json"),
        };
        bigReq.Headers.Add("X-Token", "test-token");
        using var bigResp = await http.SendAsync(bigReq);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, bigResp.StatusCode);
        Assert.Equal(40, server.Runtime.GetGlobalStateSnapshot().MasterBrightness);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_OriginCheck_AllowsLoopbackAndLocalhost_RejectsOtherOrigins()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        int port = new Uri(server.Url).Port;
        using var http = new HttpClient();
        string url = server.Url + "/api/state/global";

        async Task<HttpStatusCode> PostAsync(string? token, string? origin)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent("{\"targetFps\":30}", System.Text.Encoding.UTF8, "application/json"),
            };
            if (token != null) req.Headers.TryAddWithoutValidation("X-Token", token);
            if (origin != null) req.Headers.TryAddWithoutValidation("Origin", origin);
            using var resp = await http.SendAsync(req);
            return resp.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await PostAsync("test-token", $"http://127.0.0.1:{port}"));
        Assert.Equal(HttpStatusCode.OK, await PostAsync("test-token", $"http://localhost:{port}"));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("test-token", $"http://127.0.0.1:{port + 1}"));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("test-token", $"http://localhost:{port + 1}"));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("test-token", $"https://127.0.0.1:{port}"));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("test-token", $"http://evil.example:{port}"));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync("wrong-token", null));
        Assert.Equal(HttpStatusCode.Forbidden, await PostAsync(null, null));
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_OpenLogDirectory_CreatesDirectoryAndEnforcesAuth()
    {
        string root = Path.Combine(Path.GetTempPath(), "toplaprgb-log-open-" + Guid.NewGuid().ToString("N"));
        string dir = Path.Combine(root, "logs");
        string? opened = null;
        try
        {
            await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
            {
                State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
                Token = "test-token",
                ServeEmbeddedUi = false,
                LogDirectory = dir,
                OpenDirectory = path => { opened = path; return true; },
            });
            await server.StartAsync();
            string url = server.Url + "/api/logs/open";
            using var http = new HttpClient();

            using (var unauthorized = new HttpRequestMessage(HttpMethod.Post, url))
            using (var resp = await http.SendAsync(unauthorized))
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);

            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Headers.Add("X-Token", "test-token");
                using var resp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal(Path.GetFullPath(dir), doc.RootElement.GetProperty("directory").GetString());
            }
            Assert.True(Directory.Exists(dir));
            Assert.Equal(Path.GetFullPath(dir), opened);
            await server.StopAsync();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Server_OpenLogDirectory_ReportsFailure()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-log-fail-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var server = new TopLapRgbServer(new TopLapRgbServerOptions
            {
                State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
                Token = "test-token",
                ServeEmbeddedUi = false,
                LogDirectory = dir,
                OpenDirectory = _ => false,
            }))
            {
                await server.StartAsync();
                using var http = new HttpClient();
                using var req = new HttpRequestMessage(HttpMethod.Post, server.Url + "/api/logs/open");
                req.Headers.Add("X-Token", "test-token");
                using var resp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                Assert.Equal("open_log_dir_failed", doc.RootElement.GetProperty("error").GetString());
                Assert.NotEmpty(doc.RootElement.GetProperty("message").GetString() ?? "");
                await server.StopAsync();
            }

            await using (var server = new TopLapRgbServer(new TopLapRgbServerOptions
            {
                State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
                Token = "test-token",
                ServeEmbeddedUi = false,
            }))
            {
                await server.StartAsync();
                using var http = new HttpClient();
                using var req = new HttpRequestMessage(HttpMethod.Post, server.Url + "/api/logs/open");
                req.Headers.Add("X-Token", "test-token");
                using var resp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.InternalServerError, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                Assert.Equal("log_dir_unavailable", doc.RootElement.GetProperty("error").GetString());
                await server.StopAsync();
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Server_GetIndex_InjectsTokenWithNoStore()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
            Token = "test-token",
        });
        await server.StartAsync();
        using var http = new HttpClient();
        using var resp = await http.GetAsync(server.Url + "/");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains("no-store", resp.Headers.CacheControl?.ToString() ?? "");
        string html = await resp.Content.ReadAsStringAsync();
        Assert.Contains("name=\"token\" content=\"test-token\"", html);
        Assert.DoesNotContain("__TOKEN__", html);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_WebSocket_RequiresQueryToken()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        string wsBase = server.Url.Replace("http://", "ws://", StringComparison.Ordinal) + "/ws";

        using (var rejected = new ClientWebSocket())
        {
            await Assert.ThrowsAsync<WebSocketException>(() =>
                rejected.ConnectAsync(new Uri(wsBase), CancellationToken.None));
        }
        using (var wrong = new ClientWebSocket())
        {
            await Assert.ThrowsAsync<WebSocketException>(() =>
                wrong.ConnectAsync(new Uri(wsBase + "?token=wrong-token"), CancellationToken.None));
        }
        using (var accepted = new ClientWebSocket())
        {
            await accepted.ConnectAsync(new Uri(wsBase + "?token=test-token"), CancellationToken.None);
            Assert.Equal(WebSocketState.Open, accepted.State);
            accepted.Abort();
        }
        await server.StopAsync();
    }

    [Fact]
    public void LightingJson_SharedOptions_PreserveConverterContract()
    {
        Assert.Equal(11, LightingJson.Options.Converters.Count);
        Assert.Equal(JsonNamingPolicy.CamelCase, LightingJson.Options.PropertyNamingPolicy);
        Assert.True(LightingJson.Options.PropertyNameCaseInsensitive);
        var state = new LightingState { RunMode = RunMode.Idle, DcPolicy = DcPolicy.PowerSave };
        string json = JsonSerializer.Serialize(state, LightingJson.Options);
        Assert.Contains("\"runMode\":\"Idle\"", json);
        Assert.Contains("\"dcPolicy\":\"PowerSave\"", json);
        Assert.DoesNotContain("\"idleBehavior\"", json);
        var deviceState = new DeviceLightingState
        {
            IdleOverride = new DeviceIdleOverride { TimeoutSeconds = 30, Behavior = DeviceIdleBehavior.Eco, IdleFadeSeconds = 1, WakeFadeSeconds = 2 },
        };
        string deviceJson = JsonSerializer.Serialize(deviceState, LightingJson.Options);
        Assert.Contains("\"behavior\":\"Eco\"", deviceJson);
        Assert.Contains("\"idleFadeSeconds\":1", deviceJson);
        Assert.Contains("\"wakeFadeSeconds\":2", deviceJson);
        var preset = new FirmwarePreset("fw-3", "波浪", false, FirmwareColorBehavior.Palette7, true, true, FirmwareDirectionKind.Wave4, "Wave");
        string presetJson = JsonSerializer.Serialize(preset, LightingJson.Options);
        Assert.Contains("\"colorBehavior\":\"Palette7\"", presetJson);
        Assert.Contains("\"directionKind\":\"Wave4\"", presetJson);
        var hotkeys = new HotkeyConfig { Bindings = [new HotkeyBinding { Code = 200, Action = HotkeyAction.BrightnessDown }] };
        string doc = HotkeyConfigJson.SerializeStateDocument(DeviceDocument(state, TestLayouts.Generic()), hotkeys);
        Assert.Contains("\"action\":\"brightnessDown\"", doc);
    }

    [Fact]
    public async Task Runtime_FrameWriteFailure_StopsHardwareWithoutHandBackWrites()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));

        keyboard.FailWrites = true;
        Assert.True(await WaitUntil(() => keyboard.Faulted, 2000));
        Assert.True(await WaitUntil(() => Snapshot(events).Contains(false), 2000));
        Assert.Contains(Snapshot(logs), l => l.Contains("硬件帧写入失败"));

        await Task.Delay(100);
        int submits = keyboard.SubmitCalls;
        await Task.Delay(300);
        Assert.Equal(submits, keyboard.SubmitCalls);
        Assert.Equal(0, keyboard.HandBackCalls);
        Assert.Equal(0, keyboard.StopCalls);
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("交还固件失败"));
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("自动恢复"));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_SlowHardwareWrite_DoesNotBlockStateAccess()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        keyboard.SubmitDelayMs = 30;
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(keyboard.WriteEntered.Wait(2000));

        var next = runtime.GetStateSnapshot();
        next.Brightness = 0.5;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        runtime.ApplyState(next);
        long applyMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var snapshot = runtime.GetStateSnapshot();
        long snapshotMs = sw.ElapsedMilliseconds;

        Assert.True(applyMs < 50, $"慢帧写入期间 ApplyState 耗时 {applyMs}ms");
        Assert.True(snapshotMs < 50, $"慢帧写入期间 GetStateSnapshot 耗时 {snapshotMs}ms");
        Assert.Equal(0.5, snapshot.Brightness, 6);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_SlowStateChangedSubscriber_DoesNotBlockFrameLoop()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        int frames = 0;
        runtime.FrameRendered += (_, _, _) => Interlocked.Increment(ref frames);
        int subscriberEntered = 0;
        var releaseSubscriber = new ManualResetEventSlim(false);
        runtime.StateChanged += _ =>
        {
            Interlocked.Exchange(ref subscriberEntered, 1);
            releaseSubscriber.Wait(500);
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > 0, 2000));

        var next = runtime.GetStateSnapshot();
        next.Brightness = 0.4;
        var applyTask = Task.Run(() => runtime.ApplyState(next));
        Assert.True(await WaitUntil(() => Volatile.Read(ref subscriberEntered) == 1, 1000));
        int startCount = Volatile.Read(ref frames);
        await Task.Delay(300);
        int during = Volatile.Read(ref frames) - startCount;
        releaseSubscriber.Set();
        await applyTask;
        Assert.True(during >= 2, $"慢 StateChanged 阻塞帧循环：300ms 内仅渲染 {during} 帧");
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_ThirtyFps_SchedulesCloseToTargetRate()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var layout = TestLayouts.Generic();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(layout, WaveLayerState(30, 0), keyboard, () => true, logs);
        int frames = 0;
        runtime.FrameRendered += (_, _, _) => Interlocked.Increment(ref frames);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > 0, 2000));
        int start = Volatile.Read(ref frames);
        await Task.Delay(1000);
        int count = Volatile.Read(ref frames) - start;
        Assert.InRange(count, 27, 33);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_IdleWaveLayer_ThrottlesRenderingUntilActivity()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var layout = TestLayouts.Generic();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(layout, WaveLayerState(15, 1), keyboard, () => true, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(await WaitUntil(() => keyboard.SubmitCalls > 0, 2000));
        await Task.Delay(1300);

        int idleBaseline = keyboard.SubmitCalls;
        await Task.Delay(1000);
        int idleDelta = keyboard.SubmitCalls - idleBaseline;
        Assert.InRange(idleDelta, 0, 8);

        runtime.NotifyUserActivity();
        Assert.True(await WaitUntil(() => keyboard.SubmitCalls > idleBaseline, 1000));
        int resumeBaseline = keyboard.SubmitCalls;
        await Task.Delay(1000);
        int resumed = keyboard.SubmitCalls - resumeBaseline;
        Assert.InRange(resumed, 10, 20);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_StaticFrame_EmitsOnceAndSkipsUnchangedHardwareWrites()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var layout = TestLayouts.Generic();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(layout, StaticLayerState(30, 0), keyboard, () => true, logs);
        int frames = 0;
        runtime.FrameRendered += (_, _, _) => Interlocked.Increment(ref frames);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > 0, 2000));
        await Task.Delay(300);
        Assert.Equal(1, Volatile.Read(ref frames));
        int outputWrites = keyboard.SubmitCalls;
        await Task.Delay(300);
        Assert.Equal(1, Volatile.Read(ref frames));
        Assert.Equal(outputWrites, keyboard.SubmitCalls);

        var same = runtime.GetStateSnapshot();
        runtime.ApplyState(same);
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) >= 2, 2000));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_ConcurrentStateAndHardwareCalls_DoNotDeadlock()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));

        using var cts = new System.Threading.CancellationTokenSource(1000);
        var token = cts.Token;
        var tasks = new List<Task>
        {
            Task.Run(() =>
            {
                double brightness = 0.9;
                while (!token.IsCancellationRequested)
                {
                    brightness = brightness > 0.7 ? 0.5 : 0.9;
                    var s = runtime.GetStateSnapshot();
                    s.Brightness = brightness;
                    runtime.ApplyState(s);
                    Thread.Sleep(1);
                }
            }),
            Task.Run(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    runtime.Trigger(0, true);
                    runtime.Trigger(0, false);
                    runtime.ReleaseAll();
                    runtime.NotifyUserActivity();
                    Thread.Sleep(1);
                }
            }),
            Task.Run(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    var s = runtime.GetStateSnapshot();
                    Assert.NotNull(s.Layers);
                    Thread.Sleep(1);
                }
            }),
            Task.Run(() =>
            {
                bool active = true;
                while (!token.IsCancellationRequested)
                {
                    active = !active;
                    var s = runtime.GetStateSnapshot();
                    s.RunMode = active ? RunMode.ActiveSoftware : RunMode.Idle;
                    runtime.ApplyState(s);
                    Thread.Sleep(50);
                }
            }),
        };
        var all = Task.WhenAll(tasks);
        Assert.True(await Task.WhenAny(all, Task.Delay(5000)) == all, "并发压测超时，疑似死锁");
        await all;
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_FrameWriteFailure_RecoversWithNewHardware()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var oldKeyboard = CreateDevice();
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        ILightingDevice? failedArg = null;
        FakeLightingDevice? recoveredKeyboard = null;
        HardwareRecoveryResult? Recover(ILightingDevice failed)
        {
            Interlocked.Increment(ref recoverCalls);
            failedArg = failed;
            recoveredKeyboard = CreateDevice();
            return new HardwareRecoveryResult(recoveredKeyboard);
        }

        var events = new List<bool>();
        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        runtime.SoftwareOutputChanged += active =>
        {
            lock (events) events.Add(active);
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => oldKeyboard.SoftwareStreaming, 2000));
        oldKeyboard.FailWrites = true;

        Assert.True(await WaitUntil(() => Snapshot(events).Contains(false), 2000));
        Assert.True(await WaitUntil(() => Volatile.Read(ref recoverCalls) > 0
            && recoveredKeyboard is { } recovered && recovered.SoftwareStreaming && recovered.SubmitCalls > 0, 3000));

        Assert.Equal(1, Volatile.Read(ref recoverCalls));
        Assert.Same(oldKeyboard, failedArg);
        Assert.NotSame(oldKeyboard, recoveredKeyboard);
        Assert.True(oldKeyboard.Disposed);
        var delaySnapshot = delays.ToArray();
        Assert.Equal(TimeSpan.FromSeconds(2), delaySnapshot[0]);
        bool[] eventSnapshot = Snapshot(events);
        Assert.Contains(true, eventSnapshot);
        Assert.Contains(false, eventSnapshot);
        Assert.True(eventSnapshot.Length >= 3 && eventSnapshot[0] && !eventSnapshot[1] && eventSnapshot[2]);
        Assert.Contains(Snapshot(logs), l => l.Contains("硬件已恢复"));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_FaultedDevice_RecoversWithFreshInstanceWithoutWritingOldDevice()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var oldKeyboard = CreateDevice();
        oldKeyboard.MarkFaulted();
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        ILightingDevice? failedArg = null;
        FakeLightingDevice? recoveredKeyboard = null;
        HardwareRecoveryResult? Recover(ILightingDevice failed)
        {
            failedArg = failed;
            recoveredKeyboard = CreateDevice();
            return new HardwareRecoveryResult(recoveredKeyboard);
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        Assert.True(oldKeyboard.Faulted);
        runtime.Start();
        Assert.True(await WaitUntil(() => recoveredKeyboard is { SoftwareStreaming: true }, 3000));

        Assert.Same(oldKeyboard, failedArg);
        Assert.NotSame(oldKeyboard, recoveredKeyboard);
        Assert.Equal(0, oldKeyboard.BeginCalls);
        Assert.Equal(0, oldKeyboard.SubmitCalls);
        Assert.Equal(0, oldKeyboard.StopCalls);
        Assert.Equal(0, oldKeyboard.HandBackCalls);
        Assert.True(oldKeyboard.Disposed);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_RecoveryExhausted_StopsRetryingWithoutLogSpam()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var oldKeyboard = CreateDevice();
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        HardwareRecoveryResult? Recover(ILightingDevice failed)
        {
            Interlocked.Increment(ref recoverCalls);
            return null;
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        runtime.Start();
        Assert.True(await WaitUntil(() => oldKeyboard.SoftwareStreaming, 2000));
        oldKeyboard.FailWrites = true;

        Assert.True(await WaitUntil(() => Volatile.Read(ref recoverCalls) == 5, 3000));
        await Task.Delay(150);
        Assert.Equal(5, Volatile.Read(ref recoverCalls));
        var delaySnapshot = delays.ToArray();
        Assert.Equal(new[]
        {
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8),
            TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(30),
        }, delaySnapshot);
        int recoveryLogs = Snapshot(logs).Count(l => l.Contains("自动恢复"));
        Assert.Equal(2, recoveryLogs);
        await Task.Delay(150);
        Assert.Equal(recoveryLogs, Snapshot(logs).Count(l => l.Contains("自动恢复")));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_RecoveryConcurrentWithStateCalls_DoesNotDeadlock()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var oldKeyboard = CreateDevice();
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        HardwareRecoveryResult? Recover(ILightingDevice failed)
        {
            Interlocked.Increment(ref recoverCalls);
            return null;
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        runtime.Start();
        Assert.True(await WaitUntil(() => oldKeyboard.SoftwareStreaming, 2000));
        oldKeyboard.FailWrites = true;

        using var cts = new System.Threading.CancellationTokenSource(1000);
        var token = cts.Token;
        var tasks = new List<Task>
        {
            Task.Run(() =>
            {
                double brightness = 0.9;
                while (!token.IsCancellationRequested)
                {
                    brightness = brightness > 0.7 ? 0.5 : 0.9;
                    var s = runtime.GetStateSnapshot();
                    s.Brightness = brightness;
                    runtime.ApplyState(s);
                    Thread.Sleep(1);
                }
            }),
            Task.Run(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    runtime.Trigger(0, true);
                    runtime.Trigger(0, false);
                    runtime.ReleaseAll();
                    runtime.NotifyUserActivity();
                    Thread.Sleep(1);
                }
            }),
            Task.Run(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    runtime.AttachHardware(oldKeyboard);
                    Thread.Sleep(50);
                }
            }),
        };
        var all = Task.WhenAll(tasks);
        Assert.True(await Task.WhenAny(all, Task.Delay(5000)) == all, "恢复并发压测超时，疑似死锁");
        await all;
        Assert.True(Volatile.Read(ref recoverCalls) >= 1);
        await runtime.StopAsync();
    }

    private static TopLapRgbRuntime CreateDiscoverableRuntime(KeyboardLayout layout, LightingState state, ILightingDevice initial,
        Func<string?, IReadOnlyList<RuntimeDeviceOptions>> discoverer, List<string> logs,
        Func<ILightingDevice, HardwareRecoveryResult?>? recoverer = null)
    {
        return new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, initial),
            Devices = [new RuntimeDeviceOptions { Device = initial, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
            HardwareRecoverer = recoverer,
            DeviceDiscoverer = discoverer,
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
    }

    [Fact]
    public async Task Runtime_DeviceDiscovery_AttachesNewDeviceAndBumpsTopology()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var primary = CreateDevice();
        var discovered = new FakeLightingDevice(key: "hid:FAKE:0002:0:0");
        int discoverCalls = 0;
        string? seenPath = null;
        var logs = new List<string>();
        IReadOnlyList<RuntimeDeviceOptions> Discover(string? path)
        {
            Interlocked.Increment(ref discoverCalls);
            seenPath = path;
            return [new RuntimeDeviceOptions { Device = discovered, Layout = layout }];
        }

        await using var runtime = CreateDiscoverableRuntime(layout, state, primary, Discover, logs);
        var epochs = new List<int>();
        var changes = new List<RuntimeDeviceStateChange>();
        runtime.DevicesChanged += e => { lock (epochs) epochs.Add(e); };
        runtime.DeviceStateChanged += c => { lock (changes) changes.Add(c); };
        runtime.Start();
        Assert.True(await WaitUntil(() => primary.SoftwareStreaming, 2000));
        int epoch0 = runtime.TopologyEpoch;

        const string arrivalPath = @"\\?\hid#vid_046d&pid_c900#1";
        runtime.NotifyDeviceDiscovery(arrivalPath);
        Assert.True(await WaitUntil(() => runtime.GetDeviceViews().Count == 2 && discovered.SoftwareStreaming && discovered.SubmitCalls > 0, 3000));

        Assert.Equal(1, Volatile.Read(ref discoverCalls));
        Assert.Equal(arrivalPath, seenPath);
        Assert.Equal((epoch0 + 1) & 0xFF, runtime.TopologyEpoch);
        int[] epochSnapshot;
        lock (epochs) epochSnapshot = [.. epochs];
        Assert.Equal(new[] { (epoch0 + 1) & 0xFF }, epochSnapshot);
        RuntimeDeviceStateChange[] changeSnapshot;
        lock (changes) changeSnapshot = [.. changes];
        Assert.Contains(changeSnapshot, c => c.DeviceKey == discovered.Key.Value && c.Reason == "attached" && c.Attached && !c.Faulted);
        var views = runtime.GetDeviceViews();
        Assert.Equal(discovered.Key.Value, views[1].DeviceKey);
        Assert.True(views[1].Attached);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_DeviceDiscovery_SkipsAlreadyAttachedDeviceWithoutTopologyChange()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var primary = CreateDevice();
        var duplicate = new FakeLightingDevice(key: primary.Key.Value);
        int discoverCalls = 0;
        var logs = new List<string>();
        IReadOnlyList<RuntimeDeviceOptions> Discover(string? path)
        {
            Interlocked.Increment(ref discoverCalls);
            return [new RuntimeDeviceOptions { Device = duplicate, Layout = layout }];
        }

        await using var runtime = CreateDiscoverableRuntime(layout, state, primary, Discover, logs);
        int topologyEvents = 0;
        int stateEvents = 0;
        runtime.DevicesChanged += _ => Interlocked.Increment(ref topologyEvents);
        runtime.DeviceStateChanged += _ => Interlocked.Increment(ref stateEvents);
        runtime.Start();
        Assert.True(await WaitUntil(() => primary.SoftwareStreaming && primary.SubmitCalls > 0, 2000));
        int epoch0 = runtime.TopologyEpoch;
        int primarySubmits = primary.SubmitCalls;

        runtime.NotifyDeviceDiscovery();
        Assert.True(await WaitUntil(() => duplicate.Disposed, 2000));

        Assert.Equal(1, Volatile.Read(ref discoverCalls));
        Assert.Equal(epoch0, runtime.TopologyEpoch);
        Assert.Equal(0, Volatile.Read(ref topologyEvents));
        Assert.Equal(0, Volatile.Read(ref stateEvents));
        Assert.Single(runtime.GetDeviceViews());
        Assert.True(primary.SoftwareStreaming);
        Assert.True(await WaitUntil(() => primary.SubmitCalls > primarySubmits, 2000));
        Assert.False(duplicate.SoftwareStreaming);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_DeviceDiscovery_ReattachesDetachedSlotWithoutTopologyChange()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var primary = CreateDevice();
        var replacement = new FakeLightingDevice(key: primary.Key.Value);
        var logs = new List<string>();
        IReadOnlyList<RuntimeDeviceOptions> Discover(string? path) => [new RuntimeDeviceOptions { Device = replacement, Layout = layout }];

        await using var runtime = CreateDiscoverableRuntime(layout, state, primary, Discover, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => primary.SoftwareStreaming, 2000));
        int epoch0 = runtime.TopologyEpoch;
        Assert.True(runtime.DetachDevice(primary.Key.Value));
        Assert.False(runtime.GetDeviceViews()[0].Attached);
        Assert.Equal(epoch0, runtime.TopologyEpoch);
        int topologyEvents = 0;
        runtime.DevicesChanged += _ => Interlocked.Increment(ref topologyEvents);

        runtime.NotifyDeviceDiscovery();
        Assert.True(await WaitUntil(() => runtime.GetDeviceViews()[0].Attached && replacement.SoftwareStreaming && replacement.SubmitCalls > 0, 3000));

        Assert.Equal(epoch0, runtime.TopologyEpoch);
        Assert.Equal(0, Volatile.Read(ref topologyEvents));
        Assert.True(runtime.GetDeviceViews()[0].Attached);
        Assert.False(runtime.GetDeviceViews()[0].Faulted);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_DeviceDiscovery_IsolatesDiscovererFailureAndDuplicates()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var primary = CreateDevice();
        var first = new FakeLightingDevice(key: "hid:FAKE:0002:0:0");
        var second = new FakeLightingDevice(key: "hid:FAKE:0002:0:0");
        int discoverCalls = 0;
        var logs = new List<string>();
        IReadOnlyList<RuntimeDeviceOptions> Discover(string? path)
        {
            if (Interlocked.Increment(ref discoverCalls) == 1) throw new InvalidOperationException("boom");
            return
            [
                new RuntimeDeviceOptions { Device = first, Layout = layout },
                new RuntimeDeviceOptions { Device = second, Layout = layout },
                new RuntimeDeviceOptions { Device = null, Layout = layout },
            ];
        }

        await using var runtime = CreateDiscoverableRuntime(layout, state, primary, Discover, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => primary.SoftwareStreaming, 2000));
        int epoch0 = runtime.TopologyEpoch;

        runtime.NotifyDeviceDiscovery();
        Assert.True(await WaitUntil(() => Snapshot(logs).Any(l => l.Contains("设备发现异常", StringComparison.Ordinal)), 2000));
        Assert.Single(runtime.GetDeviceViews());
        Assert.Equal(epoch0, runtime.TopologyEpoch);
        int primarySubmits = primary.SubmitCalls;
        Assert.True(await WaitUntil(() => primary.SubmitCalls > primarySubmits, 2000));

        runtime.NotifyDeviceDiscovery();
        Assert.True(await WaitUntil(() => runtime.GetDeviceViews().Count == 2 && first.SoftwareStreaming, 3000));
        Assert.True(await WaitUntil(() => second.Disposed, 2000));
        Assert.False(second.SoftwareStreaming);
        Assert.Equal((epoch0 + 1) & 0xFF, runtime.TopologyEpoch);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_RemoveDevice_BumpsTopologyAndStopsSlotOutput()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var primary = new FakeLightingDevice(key: "hid:FAKE:0001:0:0");
        var aux = new FakeLightingDevice(key: "hid:FAKE:0002:0:0");
        var logs = new List<string>();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DocumentForDevices((primary, layout), (aux, layout)),
            Devices =
            [
                new RuntimeDeviceOptions { Device = primary, Layout = layout },
                new RuntimeDeviceOptions { Device = aux, Layout = layout },
            ],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
        var epochs = new List<int>();
        runtime.DevicesChanged += e => { lock (epochs) epochs.Add(e); };
        runtime.Start();
        Assert.True(await WaitUntil(() => primary.SoftwareStreaming && aux.SoftwareStreaming, 2000));
        int epoch0 = runtime.TopologyEpoch;

        Assert.True(runtime.RemoveDevice(aux.Key.Value));
        Assert.True(await WaitUntil(() => runtime.GetDeviceViews().Count == 1, 1000));
        Assert.Equal((epoch0 + 1) & 0xFF, runtime.TopologyEpoch);
        int[] epochSnapshot;
        lock (epochs) epochSnapshot = [.. epochs];
        Assert.Equal(new[] { (epoch0 + 1) & 0xFF }, epochSnapshot);
        Assert.Single(runtime.GetDeviceViews());
        Assert.False(aux.SoftwareStreaming);
        Assert.False(runtime.RemoveDevice(aux.Key.Value));
        Assert.Equal((epoch0 + 1) & 0xFF, runtime.TopologyEpoch);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_DeviceDiscovery_ReplacesVirtualPlaceholder()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var doc = new LightingStateDocument
        {
            Global = new GlobalLightingState { Lifecycle = AppLifecycle.Active, WakeFadeSeconds = 0 },
        };
        doc.Devices["default"] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            Brightness = 0.4,
            TargetFps = 15,
            Layers = state.Layers,
        };
        var discovered = new FakeLightingDevice(key: "hid:FAKE:0009:0:0");
        var logs = new List<string>();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = null, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
            DeviceDiscoverer = _ => [new RuntimeDeviceOptions { Device = discovered, Layout = layout }],
            Log = m =>
            {
                lock (logs) logs.Add(m);
            },
        });
        runtime.Start();
        await Task.Delay(100);
        int epoch0 = runtime.TopologyEpoch;

        runtime.NotifyDeviceDiscovery();
        Assert.True(await WaitUntil(() => discovered.SoftwareStreaming && runtime.GetDeviceViews().Count == 1, 3000));

        Assert.Equal((epoch0 + 1) & 0xFF, runtime.TopologyEpoch);
        var view = runtime.GetDeviceViews()[0];
        Assert.Equal(discovered.Key.Value, view.DeviceKey);
        Assert.True(view.Attached);
        Assert.Equal(0.4, view.State.Brightness, 6);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_NotifyHardwareChanged_TriggersRecoveryOnce()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var oldKeyboard = CreateDevice();
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        FakeLightingDevice? recoveredKeyboard = null;
        HardwareRecoveryResult? Recover(ILightingDevice failed)
        {
            Interlocked.Increment(ref recoverCalls);
            recoveredKeyboard = CreateDevice();
            return new HardwareRecoveryResult(recoveredKeyboard);
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        var firstDelayEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstDelay = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int delayCalls = 0;
        runtime.RecoveryDelay = async (delay, token) =>
        {
            lock (delays) delays.Add(delay);
            if (Interlocked.Increment(ref delayCalls) == 1)
            {
                firstDelayEntered.TrySetResult(true);
                await releaseFirstDelay.Task.WaitAsync(token).ConfigureAwait(false);
            }
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => oldKeyboard.SoftwareStreaming, 2000));

        runtime.NotifyHardwareChanged();
        Assert.True(await WaitUntil(() => firstDelayEntered.Task.IsCompleted, 2000));
        Parallel.For(0, 8, _ => runtime.NotifyHardwareChanged());
        releaseFirstDelay.TrySetResult(true);

        Assert.True(await WaitUntil(() => Volatile.Read(ref recoverCalls) == 1
            && recoveredKeyboard is { SoftwareStreaming: true }, 3000));
        await Task.Delay(150);
        Assert.Equal(1, Volatile.Read(ref recoverCalls));
        Assert.Equal(TimeSpan.FromMilliseconds(150), delays[0]);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_NotifyHardwareChanged_FailureFallsBackToStandardBackoff()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var oldKeyboard = CreateDevice();
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        HardwareRecoveryResult? Recover(ILightingDevice failed)
        {
            Interlocked.Increment(ref recoverCalls);
            return null;
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        runtime.Start();
        Assert.True(await WaitUntil(() => oldKeyboard.SoftwareStreaming, 2000));

        runtime.NotifyHardwareChanged();
        Assert.True(await WaitUntil(() => Volatile.Read(ref recoverCalls) == 5, 3000));
        await Task.Delay(150);
        Assert.Equal(5, Volatile.Read(ref recoverCalls));
        var delaySnapshot = delays.ToArray();
        Assert.Equal(new[]
        {
            TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(16),
        }, delaySnapshot);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_NotifyHardwareChanged_WithoutRecovererOrAfterStop_IsIgnored()
    {
        var logs = new List<string>();
        var layout = TestLayouts.Generic();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout),
            Log = msg =>
            {
                lock (logs) logs.Add(msg);
            },
        });
        runtime.Start();
        runtime.NotifyHardwareChanged();
        await Task.Delay(100);
        await runtime.StopAsync();
        runtime.NotifyHardwareChanged();

        int recoverCalls = 0;
        await using var stopped = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout),
            HardwareRecoverer = _ =>
            {
                Interlocked.Increment(ref recoverCalls);
                return null;
            },
        });
        stopped.Start();
        await stopped.StopAsync();
        stopped.NotifyHardwareChanged();
        await Task.Delay(100);
        Assert.Equal(0, recoverCalls);
        string[] snapshot;
        lock (logs) snapshot = logs.ToArray();
        Assert.DoesNotContain(snapshot, l => l.Contains("自动恢复"));
    }

    [Fact]
    public async Task Runtime_ResumeOutput_ResumesHardwareThroughRecovery()
    {
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var oldKeyboard = CreateDevice();
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        FakeLightingDevice? recoveredKeyboard = null;
        HardwareRecoveryResult? Recover(ILightingDevice failed)
        {
            Interlocked.Increment(ref recoverCalls);
            recoveredKeyboard = CreateDevice();
            return new HardwareRecoveryResult(recoveredKeyboard);
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        runtime.Start();
        Assert.True(await WaitUntil(() => oldKeyboard.SoftwareStreaming, 2000));
        runtime.SuspendOutput();
        Assert.True(oldKeyboard.SoftwareStreaming);
        Assert.Equal(0, oldKeyboard.HandBackCalls);
        Assert.True(await WaitUntil(() => oldKeyboard.LastSubmittedFrame is { Length: > 0 } black
            && black.All(p => p.R == 0f && p.G == 0f && p.B == 0f), 2000));
        Assert.True(runtime.ResumeOutput());
        Assert.True(await WaitUntil(() => Volatile.Read(ref recoverCalls) == 1
            && recoveredKeyboard is { SoftwareStreaming: true }, 3000));
        Assert.False(runtime.ResumeOutput());
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_AudioRecording_FollowsAudioLayerVisibility()
    {
        var layout = TestLayouts.Generic();
        var state = StaticLayerState(15, 0);
        var audio = new SwitchableAudio();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout),
            Devices = [new RuntimeDeviceOptions { Device = null, Layout = layout }],
            Audio = audio,
            FrameDemand = () => false,
            Log = _ => { },
        });
        runtime.SignalSourceReleaseGrace = TimeSpan.FromMilliseconds(80);
        Assert.False(audio.IsRecording);
        Assert.Equal(0, audio.StartCalls);
        Assert.Equal(0, audio.StopCalls);

        var visible = runtime.GetStateSnapshot();
        visible.Layers.Add(new LayerState { Id = "music", Effect = AudioVizEffect.EffectId, Visible = true });
        runtime.ApplyState(visible);
        Assert.True(audio.IsRecording);
        Assert.Equal(1, audio.StartCalls);
        Assert.Equal(0, audio.StopCalls);

        // 切换后短暂停用再恢复：在释放宽限内复用采集，不重建。
        var hidden = runtime.GetStateSnapshot();
        hidden.Layers.First(l => l.Id == "music").Visible = false;
        runtime.ApplyState(hidden);
        Assert.True(audio.IsRecording);
        var shown = runtime.GetStateSnapshot();
        shown.Layers.First(l => l.Id == "music").Visible = true;
        runtime.ApplyState(shown);
        await Task.Delay(150);
        Assert.True(audio.IsRecording);
        Assert.Equal(1, audio.StartCalls);
        Assert.Equal(0, audio.StopCalls);

        var hiddenAgain = runtime.GetStateSnapshot();
        hiddenAgain.Layers.First(l => l.Id == "music").Visible = false;
        runtime.ApplyState(hiddenAgain);
        Assert.True(audio.IsRecording);
        Assert.True(await WaitUntil(() => audio.StopCalls == 1, 2000));
        Assert.False(audio.IsRecording);

        var shownAgain = runtime.GetStateSnapshot();
        shownAgain.Layers.First(l => l.Id == "music").Visible = true;
        runtime.ApplyState(shownAgain);
        Assert.True(audio.IsRecording);
        Assert.Equal(2, audio.StartCalls);

        var removed = runtime.GetStateSnapshot();
        removed.Layers.RemoveAll(l => l.Effect == AudioVizEffect.EffectId);
        runtime.ApplyState(removed);
        Assert.True(await WaitUntil(() => audio.StopCalls == 2, 2000));
    }

    [Fact]
    public async Task Runtime_ScreenSampling_FollowsScreenLayerVisibility()
    {
        var layout = TestLayouts.Generic();
        var state = StaticLayerState(15, 0);
        var screen = new SwitchableScreen();
        var (keyboard, _) = CreateFirmwareDevice();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, keyboard),
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
            Screen = screen,
            FrameDemand = () => false,
            Log = _ => { },
        });
        runtime.SignalSourceReleaseGrace = TimeSpan.FromMilliseconds(80);
        Assert.False(screen.IsSampling);

        var visible = runtime.GetStateSnapshot();
        visible.Layers.Add(new LayerState { Id = "desk", Effect = ScreenAmbientEffect.EffectId, Visible = true });
        runtime.ApplyState(visible);
        Assert.True(screen.IsSampling);
        Assert.Equal(1, screen.StartCalls);

        var hidden = runtime.GetStateSnapshot();
        hidden.Layers.First(l => l.Id == "desk").Visible = false;
        runtime.ApplyState(hidden);
        Assert.True(screen.IsSampling);
        Assert.True(await WaitUntil(() => screen.StopCalls == 1, 2000));
        Assert.False(screen.IsSampling);

        var firmware = runtime.GetStateSnapshot();
        firmware.Layers.First(l => l.Id == "desk").Visible = true;
        firmware.RunMode = RunMode.FirmwareNative;
        runtime.ApplyState(firmware);
        await Task.Delay(120);
        Assert.False(screen.IsSampling);

        var software = runtime.GetStateSnapshot();
        software.RunMode = RunMode.ActiveSoftware;
        runtime.ApplyState(software);
        Assert.True(screen.IsSampling);
        Assert.Equal(2, screen.StartCalls);
    }

    [Fact]
    public async Task Runtime_SuspendReleasesSignalSourcesAndResumeRestarts()
    {
        var layout = TestLayouts.Generic();
        var state = StaticLayerState(15, 0);
        state.Layers.Add(new LayerState { Id = "music", Effect = AudioVizEffect.EffectId, Visible = true });
        var audio = new SwitchableAudio();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout),
            Devices = [new RuntimeDeviceOptions { Device = null, Layout = layout }],
            Audio = audio,
            FrameDemand = () => false,
            Log = _ => { },
        });
        Assert.Equal(1, audio.StartCalls);
        runtime.SuspendOutput();
        Assert.True(audio.StopCalls == 1);
        Assert.True(runtime.ResumeOutput());
        Assert.Equal(2, audio.StartCalls);
    }

    [Fact]
    public async Task Server_StopAsync_BroadcastsShutdownAndRejectsMalformedQuery()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        string wsUrl = server.Url.Replace("http://", "ws://", StringComparison.Ordinal) + "/ws?token=test-token";
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(wsUrl), CancellationToken.None);
        int port = new Uri(server.Url).Port;

        using (var tcp = new System.Net.Sockets.TcpClient())
        {
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            using var stream = tcp.GetStream();
            byte[] request = Encoding.ASCII.GetBytes(
                $"GET /ws?token=%ZZ HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Version: 13\r\n\r\n");
            await stream.WriteAsync(request);
            var buf = new byte[512];
            int read = await stream.ReadAsync(buf);
            Assert.Contains("403", Encoding.ASCII.GetString(buf, 0, read).Split("\r\n")[0]);
        }

        var receive = ReceiveUntilAsync(socket, b =>
            Encoding.UTF8.GetString(b.AsSpan(1)).Contains("\"type\":\"shutdown\""), 2000);
        await server.StopAsync();
        byte[] message = await receive;
        Assert.Equal(0x02, message[0]);
        Assert.Contains("\"type\":\"shutdown\"", Encoding.UTF8.GetString(message.AsSpan(1)));
    }

    [Fact]
    public async Task Server_StartAsync_ExposesLoopbackUrlAndReleasesPortOnStop()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        Assert.StartsWith("http://127.0.0.1:", server.Url);
        int port = new Uri(server.Url).Port;
        Assert.InRange(port, 1, 65535);

        using var http = new HttpClient();
        using (var resp = await http.GetAsync(server.Url + "/api/state"))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            string body = await resp.Content.ReadAsStringAsync();
            Assert.Contains("\"global\"", body);
            Assert.Contains("\"devices\"", body);
        }
        using (var socket = new ClientWebSocket())
        {
            string wsUrl = server.Url.Replace("http://", "ws://", StringComparison.Ordinal) + "/ws?token=test-token";
            await socket.ConnectAsync(new Uri(wsUrl), CancellationToken.None);
            Assert.Equal(WebSocketState.Open, socket.State);
            socket.Abort();
        }

        await server.StopAsync();
        bool rebound = false;
        for (int attempt = 0; attempt < 20 && !rebound; attempt++)
        {
            try
            {
                using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port);
                probe.Start();
                probe.Stop();
                rebound = true;
            }
            catch (System.Net.Sockets.SocketException)
            {
                await Task.Delay(50);
            }
        }
        Assert.True(rebound, $"端口 {port} 在 StopAsync 后未释放");
    }

    [Fact]
    public async Task Server_AttachedRuntime_StopAsync_KeepsRuntimeRunning()
    {
        var layout = TestLayouts.Generic();
        int frames = 0;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout),
            Devices = [new RuntimeDeviceOptions { Device = null, Layout = layout }],
            FrameDemand = () => true,
            Log = _ => { },
        });
        runtime.FrameRendered += (_, _, _) => Interlocked.Increment(ref frames);
        runtime.Start();
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > 0, 2000));

        var server = new TopLapRgbServer(runtime, new TopLapRgbConsoleOptions
        {
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        using (var ws = await ConnectWsAsync(server))
        {
            Assert.Equal(WebSocketState.Open, ws.State);
            ws.Abort();
        }
        await server.StopAsync();
        int afterStop = Volatile.Read(ref frames);
        await Task.Delay(300);
        Assert.True(Volatile.Read(ref frames) > afterStop, "停止监听后外部 Runtime 应继续渲染");

        await server.DisposeAsync();
        int afterDispose = Volatile.Read(ref frames);
        await Task.Delay(300);
        Assert.True(Volatile.Read(ref frames) > afterDispose, "释放监听壳后外部 Runtime 应继续运行");
    }

    [Fact]
    public async Task Server_AttachedRuntime_RestartRefreshesTopologyAndDoesNotDoubleSubscribe()
    {
        var layout = TestLayouts.Generic();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout),
            Devices = [new RuntimeDeviceOptions { Device = null, Layout = layout }],
            FrameDemand = () => true,
            Log = _ => { },
        });
        runtime.Start();
        await using var server = new TopLapRgbServer(runtime, new TopLapRgbConsoleOptions
        {
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        using (var ws = await ConnectWsAsync(server))
        {
            await ReceiveUntilAsync(ws, m => m.Length > 0 && m[0] == 0x01, 3000);
            var second = new FakeLightingDevice(key: "hid:FAKE:0002:0:0");
            Assert.True(runtime.AttachDevice(second, layout));
            byte[] changed = await ReceiveUntilAsync(ws, m => IsWsEvent(m, "devices-changed"), 3000);
            using (var doc = ParseWsEvent(changed))
                Assert.Equal(runtime.TopologyEpoch, doc.RootElement.GetProperty("topologyEpoch").GetInt32());
            ws.Abort();
        }
        await server.StopAsync();

        var third = new FakeLightingDevice(key: "hid:FAKE:0003:0:0");
        Assert.True(runtime.AttachDevice(third, layout));
        int epoch = runtime.TopologyEpoch;
        await server.StartAsync();
        using (var ws = await ConnectWsAsync(server))
        {
            byte[] frame = await ReceiveUntilAsync(ws, m => m.Length >= 3 && m[0] == 0x01 && m[1] == 1, 3000);
            Assert.Equal(3 + layout.Leds.Length * 3, frame.Length);
            Assert.Equal(epoch & 0xFF, frame[2]);

            var fourth = new FakeLightingDevice(key: "hid:FAKE:0004:0:0");
            Assert.True(runtime.AttachDevice(fourth, layout));
            int changedCount = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 400)
            {
                byte[] msg;
                try { msg = await ReceiveBinaryAsync(ws, Math.Max(1, 400 - (int)sw.ElapsedMilliseconds)); }
                catch (OperationCanceledException) { break; }
                if (IsWsEvent(msg, "devices-changed")) changedCount++;
            }
            Assert.Equal(1, changedCount);
            ws.Abort();
        }
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_AttachedRuntime_FrameDemandTracksWebSocketClients()
    {
        var layout = TestLayouts.Generic();
        int frames = 0;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout),
            Devices = [new RuntimeDeviceOptions { Device = null, Layout = layout }],
            FrameDemand = () => false,
            Log = _ => { },
        });
        runtime.FrameRendered += (_, _, _) => Interlocked.Increment(ref frames);
        runtime.Start();
        await Task.Delay(200);
        Assert.Equal(0, Volatile.Read(ref frames));

        await using var server = new TopLapRgbServer(runtime, new TopLapRgbConsoleOptions
        {
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        await Task.Delay(200);
        Assert.Equal(0, Volatile.Read(ref frames));

        using (var ws = await ConnectWsAsync(server))
        {
            Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > 0, 2000));
            ws.Abort();
        }
        Assert.True(await WaitUntil(() =>
        {
            int before = Volatile.Read(ref frames);
            Thread.Sleep(150);
            return Volatile.Read(ref frames) == before;
        }, 3000));
        int stopped = Volatile.Read(ref frames);

        using (var ws = await ConnectWsAsync(server))
        {
            Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > stopped, 2000));
            ws.Abort();
        }
        await server.StopAsync();
        int afterStop = Volatile.Read(ref frames);
        await Task.Delay(200);
        Assert.Equal(afterStop, Volatile.Read(ref frames));
    }

    [Fact]
    public async Task Server_OwnedRuntime_StopIsIdempotentAndStopsRuntime()
    {
        var layout = TestLayouts.Generic();
        int frames = 0;
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = null, Layout = layout }],
            Log = _ => { },
        });
        server.Runtime.FrameRendered += (_, _, _) => Interlocked.Increment(ref frames);
        await server.StartAsync();
        using (var ws = await ConnectWsAsync(server))
        {
            Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > 0, 2000));
            ws.Abort();
        }
        await server.StopAsync();
        await server.StopAsync();
        int stopped = Volatile.Read(ref frames);
        await Task.Delay(200);
        Assert.Equal(stopped, Volatile.Read(ref frames));
    }

    [Fact]
    public async Task Runtime_ApplyHotkeysAsync_ReconfiguresSubscriptionsAndRaisesStateDirty()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeAcpiKeyEventSource();
        var defaultHotkeys = new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 25,
            Bindings =
            [
                new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown },
                new HotkeyBinding { Code = 178, Action = HotkeyAction.BrightnessUp },
            ],
        };
        await using var runtime = CreateRuntime(keyboard, () => false, events, logs, source, defaultHotkeys);
        var dirty = new List<string>();
        runtime.StateDirty += reason =>
        {
            lock (dirty) dirty.Add(reason);
        };
        runtime.Start();
        int[] defaultCodes = [177, 178];
        Assert.Equal(defaultCodes, source.SubscribedCodes.OrderBy(c => c).ToArray());

        source.Raise(177);
        Assert.Equal(0.75, runtime.GetStateSnapshot().Brightness, 6);
        lock (dirty) Assert.Contains("hotkey", dirty);

        var applied = await runtime.ApplyHotkeysAsync(new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 10,
            Bindings =
            [
                new HotkeyBinding { Code = 200, Action = HotkeyAction.BrightnessDown },
                new HotkeyBinding { Code = 201, Action = HotkeyAction.BrightnessUp },
            ],
        });
        Assert.Equal(10, applied.BrightnessStepPercent);
        Assert.Equal(10, runtime.GetHotkeys().BrightnessStepPercent);
        int[] hotkeyCodes = [200, 201];
        Assert.Equal(hotkeyCodes, runtime.GetHotkeys().Bindings!.Select(b => b.Code).ToArray());

        source.Raise(177);
        Assert.Equal(0.75, runtime.GetStateSnapshot().Brightness, 6);
        source.Raise(200);
        Assert.Equal(0.70, runtime.GetStateSnapshot().Brightness, 6);
        source.Raise(201);
        Assert.Equal(0.80, runtime.GetStateSnapshot().Brightness, 6);

        var off = await runtime.ApplyHotkeysAsync(new HotkeyConfig
        {
            Enabled = false,
            BrightnessStepPercent = 10,
            Bindings = [new HotkeyBinding { Code = 200, Action = HotkeyAction.BrightnessDown }],
        });
        Assert.False(off.Enabled);
        Assert.False(runtime.GetHotkeys().Enabled);
        source.Raise(200);
        Assert.Equal(0.80, runtime.GetStateSnapshot().Brightness, 6);
        Assert.False(source.Disposed);
        Assert.Null(runtime.OwnedKeySource);

        await runtime.StopAsync();
        Assert.True(source.AllSubscriptionsDisposed);
        Assert.False(source.Disposed);
    }

    [Fact]
    public async Task Server_State_ExposesHardwareCapabilitiesAndLeaseWarning()
    {
        var layout = TestLayouts.Generic();
        var keyboard = new FakeLightingDevice(key: "hid:FAKE:0009:0:0");
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = null,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout, LeaseWarning = "device busy" }],
        });
        await server.StartAsync();
        using var http = new HttpClient();
        using var resp = await http.GetAsync(server.Url + "/api/state");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("topologyEpoch", out _));
        Assert.True(root.TryGetProperty("powerEnv", out _));
        Assert.True(root.TryGetProperty("global", out _));
        Assert.True(root.TryGetProperty("effects", out _));
        Assert.False(root.TryGetProperty("layout", out _));
        Assert.False(root.TryGetProperty("state", out _));
        Assert.False(root.TryGetProperty("firmware", out _));
        var caps = root.GetProperty("capabilities");
        Assert.True(caps.GetProperty("audioAvailable").GetBoolean());
        Assert.True(caps.GetProperty("screenAvailable").GetBoolean());
        Assert.False(caps.GetProperty("telemetryAvailable").GetBoolean());
        Assert.Empty(caps.GetProperty("acpiKeys").EnumerateArray());
        var devices = root.GetProperty("devices");
        Assert.Equal(1, devices.GetArrayLength());
        var device = devices[0];
        Assert.Equal(0, device.GetProperty("devIdx").GetInt32());
        Assert.Equal("hid:FAKE:0009:0:0", device.GetProperty("deviceKey").GetString());
        Assert.True(device.GetProperty("attached").GetBoolean());
        Assert.False(device.GetProperty("faulted").GetBoolean());
        Assert.Equal("device busy", device.GetProperty("leaseWarning").GetString());
        var deviceCaps = device.GetProperty("capabilities");
        Assert.False(deviceCaps.GetProperty("supportsFirmwareRead").GetBoolean());
        Assert.False(deviceCaps.GetProperty("supportsFirmwarePersist").GetBoolean());
        Assert.True(device.TryGetProperty("layout", out _));
        Assert.True(device.TryGetProperty("firmware", out _));
        Assert.True(device.TryGetProperty("state", out _));
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_State_TracksScreenBackendPreferenceAndActualBackend()
    {
        var layout = TestLayouts.Generic();
        var screen = new SwitchableScreen { ActiveBackend = "GDI" };
        var document = DeviceDocument(DefaultState.Create(), layout);
        document.Global.ScreenBackendPref = LightingOptions.ScreenBackendGdi;
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = document,
            Token = "test-token",
            ServeEmbeddedUi = false,
            Screen = screen,
            Devices = [new RuntimeDeviceOptions { Device = null, Layout = layout }],
        });
        Assert.Equal("GDI", screen.Preference);
        await server.StartAsync();
        using var http = new HttpClient();
        using (var resp = await http.GetAsync(server.Url + "/api/state"))
        using (var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("GDI", doc.RootElement.GetProperty("capabilities").GetProperty("screenBackend").GetString());
        }

        screen.ActiveBackend = "DXGI";
        var global = server.Runtime.GetGlobalStateSnapshot();
        global.ScreenBackendPref = LightingOptions.ScreenBackendDxgi;
        server.Runtime.ApplyGlobalState(global);
        Assert.Equal("DXGI", screen.Preference);
        using (var resp = await http.GetAsync(server.Url + "/api/state"))
        using (var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("DXGI", doc.RootElement.GetProperty("capabilities").GetProperty("screenBackend").GetString());
        }
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_State_ReportsAcpiKeysAndGeneratesDefaultBindings()
    {
        var layout = TestLayouts.Generic();
        var acpi = new FakeAcpiKeyEventSource();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout),
            Token = "test-token",
            ServeEmbeddedUi = false,
            AcpiKeyEvents = acpi,
            AcpiKeys = [178, 177, 177],
            Hotkeys = HotkeyConfig.CreateDefault(),
            Devices = [new RuntimeDeviceOptions { Device = null, Layout = layout }],
        });
        var hotkeys = server.Runtime.GetHotkeys();
        var bindings = hotkeys.Bindings!;
        Assert.Equal([177, 178], bindings.Select(b => b.Code).ToArray());
        Assert.Equal(HotkeyAction.BrightnessDown, bindings[0].Action);
        Assert.Equal(HotkeyAction.BrightnessUp, bindings[1].Action);
        await server.StartAsync();
        using var http = new HttpClient();
        using (var resp = await http.GetAsync(server.Url + "/api/state"))
        using (var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()))
        {
            int[] keys = doc.RootElement.GetProperty("capabilities").GetProperty("acpiKeys").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            Assert.Equal([177, 178], keys);
        }

        var applied = await server.Runtime.ApplyHotkeysAsync(new HotkeyConfig
        {
            Enabled = true,
            BrightnessStepPercent = 10,
            Bindings = [new HotkeyBinding { Code = 190, Action = HotkeyAction.RestoreSoftware }],
        });
        Assert.Equal([190], applied.Bindings!.Select(b => b.Code).ToArray());
        var regenerated = await server.Runtime.ApplyHotkeysAsync(new HotkeyConfig { Enabled = true, Bindings = [] });
        Assert.Equal([177, 178], regenerated.Bindings!.Select(b => b.Code).ToArray());
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwarePreset_SwitchesAndValidates()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var (keyboard, firmware) = CreateFirmwareDevice();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
        });
        await server.StartAsync();
        using var http = new HttpClient();
        string presetUrl = server.Url + "/api/firmware/preset";

        async Task<HttpResponseMessage> PostAsync(string? token, string body)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, presetUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (token != null) req.Headers.Add("X-Token", token);
            return await http.SendAsync(req);
        }

        using (var denied = await PostAsync(null, "{\"presetId\":\"fw-2\"}"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        using (var ok = await PostAsync("test-token", "{\"presetId\":\"fw-2\",\"persist\":false}"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var body = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
            Assert.Equal("fw-2", body.RootElement.GetProperty("presetId").GetString());
            Assert.False(body.RootElement.GetProperty("persist").GetBoolean());
        }
        Assert.Equal("fw-2", firmware.State.ActivePreset);
        Assert.Equal(1, firmware.SwitchCalls);

        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.True(root.GetProperty("devices")[0].GetProperty("attached").GetBoolean());
            Assert.False(root.GetProperty("devices")[0].GetProperty("faulted").GetBoolean());
            Assert.Equal("fw-2", root.GetProperty("devices")[0].GetProperty("firmware").GetProperty("activePreset").GetString());
            Assert.True(root.GetProperty("devices")[0].GetProperty("capabilities").GetProperty("supportsFirmwareRead").GetBoolean());
            Assert.True(root.GetProperty("devices")[0].GetProperty("capabilities").GetProperty("supportsFirmwarePersist").GetBoolean());
        }

        using (var missing = await PostAsync("test-token", "{\"presetId\":\"fw-999\"}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            using var body = JsonDocument.Parse(await missing.Content.ReadAsStringAsync());
            Assert.Equal("preset_not_found", body.RootElement.GetProperty("error").GetString());
        }
        using (var badJson = await PostAsync("test-token", "{nope"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);
            using var body = JsonDocument.Parse(await badJson.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", body.RootElement.GetProperty("error").GetString());
        }
        using (var missingId = await PostAsync("test-token", "{\"persist\":false}"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingId.StatusCode);
            using var body = JsonDocument.Parse(await missingId.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", body.RootElement.GetProperty("error").GetString());
        }
        using (var badType = await PostAsync("test-token", "{\"presetId\":\"fw-2\",\"persist\":\"yes\"}"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);
            using var body = JsonDocument.Parse(await badType.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", body.RootElement.GetProperty("error").GetString());
        }
        using (var big = await PostAsync("test-token", new string(' ', 16 * 1024 + 1)))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        }
        Assert.Equal("fw-2", firmware.State.ActivePreset);
        Assert.False(keyboard.SoftwareStreaming);
        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            Assert.Equal("Active", doc.RootElement.GetProperty("global").GetProperty("lifecycle").GetString());
            Assert.Equal("Firmware", doc.RootElement.GetProperty("devices")[0].GetProperty("state").GetProperty("controlSource").GetString());
            Assert.Equal("fw-2", doc.RootElement.GetProperty("devices")[0].GetProperty("firmware").GetProperty("activePreset").GetString());
        }
        int outputsAfterSwitch = keyboard.SubmitCalls;
        await Task.Delay(300);
        Assert.Equal(outputsAfterSwitch, keyboard.SubmitCalls);
        Assert.False(keyboard.SoftwareStreaming);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwarePreset_AcceptsParamsAndExposesCapabilitiesAndCurrentParams()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var (keyboard, firmware) = CreateFirmwareDevice();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
        });
        await server.StartAsync();
        using var http = new HttpClient();
        string presetUrl = server.Url + "/api/firmware/preset";

        async Task<HttpResponseMessage> PostAsync(string body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, presetUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Token", "test-token");
            return await http.SendAsync(req);
        }

        const string body = """
            {
              "presetId": "fw-3",
              "persist": true,
              "brightness": 80,
              "speed": 9,
              "direction": 3,
              "colors": ["#112233", { "r": 4, "g": 5, "b": 6 }]
            }
            """;
        using (var ok = await PostAsync(body))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var doc = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.Equal("fw-3", root.GetProperty("presetId").GetString());
            Assert.True(root.GetProperty("persist").GetBoolean());
            var applied = root.GetProperty("params");
            Assert.Equal(80, applied.GetProperty("brightness").GetInt32());
            Assert.Equal(9, applied.GetProperty("speed").GetInt32());
            Assert.Equal(3, applied.GetProperty("direction").GetInt32());
            Assert.Equal(2, applied.GetProperty("colors").GetArrayLength());
            Assert.Equal(17, applied.GetProperty("colors")[0].GetProperty("r").GetInt32());
            Assert.Equal(4, applied.GetProperty("colors")[1].GetProperty("r").GetInt32());
        }
        Assert.Equal("fw-3", firmware.State.ActivePreset);
        Assert.True(firmware.LastPersist);
        var last = Assert.IsType<FirmwareEffectParams>(firmware.LastParams);
        Assert.Equal(80, last.Brightness);
        Assert.Equal(9, last.Speed);
        Assert.Equal(3, last.Direction);
        Assert.Equal(2, last.Colors!.Count);
        Assert.Equal(new RgbColor(17, 34, 51), last.Colors[0]);
        Assert.Equal(new RgbColor(4, 5, 6), last.Colors[1]);

        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            var fwNode = doc.RootElement.GetProperty("devices")[0].GetProperty("firmware");
            var wave = fwNode.GetProperty("presets")[1];
            Assert.Equal("fw-3", wave.GetProperty("id").GetString());
            Assert.Equal("Wave", wave.GetProperty("nameEn").GetString());
            Assert.Equal("Palette7", wave.GetProperty("colorBehavior").GetString());
            Assert.True(wave.GetProperty("editableColor").GetBoolean());
            Assert.True(wave.GetProperty("hasSpeed").GetBoolean());
            Assert.Equal("Wave4", wave.GetProperty("directionKind").GetString());
            var current = fwNode.GetProperty("currentParams");
            Assert.Equal(80, current.GetProperty("brightness").GetInt32());
            Assert.Equal(9, current.GetProperty("speed").GetInt32());
            Assert.Equal(3, current.GetProperty("direction").GetInt32());
            Assert.Equal(2, current.GetProperty("colors").GetArrayLength());
        }
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwarePreset_RejectsInvalidParams()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var (keyboard, firmware) = CreateFirmwareDevice();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
        });
        await server.StartAsync();
        using var http = new HttpClient();
        string presetUrl = server.Url + "/api/firmware/preset";

        async Task AssertBadAsync(string body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, presetUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Token", "test-token");
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", doc.RootElement.GetProperty("error").GetString());
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("message").GetString()));
        }

        string tooManyColors = string.Join(",", Enumerable.Range(0, 8).Select(i => $"\"#00000{i}\""));
        string[] badBodies =
        [
            "{\"presetId\":\"fw-3\",\"brightness\":-1}",
            "{\"presetId\":\"fw-3\",\"brightness\":101}",
            "{\"presetId\":\"fw-3\",\"brightness\":1.5}",
            "{\"presetId\":\"fw-3\",\"brightness\":\"80\"}",
            "{\"presetId\":\"fw-3\",\"brightness\":null}",
            "{\"presetId\":\"fw-3\",\"speed\":0}",
            "{\"presetId\":\"fw-3\",\"speed\":11}",
            "{\"presetId\":\"fw-3\",\"speed\":true}",
            "{\"presetId\":\"fw-3\",\"direction\":-1}",
            "{\"presetId\":\"fw-3\",\"direction\":5}",
            "{\"presetId\":\"fw-3\",\"direction\":\"right\"}",
            "{\"presetId\":\"fw-3\",\"colors\":[]}",
            "{\"presetId\":\"fw-3\",\"colors\":\"#ff0000\"}",
            $"{{\"presetId\":\"fw-3\",\"colors\":[{tooManyColors}]}}",
            "{\"presetId\":\"fw-3\",\"colors\":[\"#12\"]}",
            "{\"presetId\":\"fw-3\",\"colors\":[\"red\"]}",
            "{\"presetId\":\"fw-3\",\"colors\":[{\"r\":256,\"g\":0,\"b\":0}]}",
            "{\"presetId\":\"fw-3\",\"colors\":[{\"r\":1,\"g\":2}]}",
            "{\"presetId\":\"fw-3\",\"colors\":[{\"r\":\"1\",\"g\":2,\"b\":3}]}",
        ];
        foreach (string body in badBodies) await AssertBadAsync(body);

        Assert.Equal(0, firmware.SwitchCalls);
        Assert.Null(firmware.LastParams);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwarePreset_AppliesTuningParamsAndReportsState()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var firmware = new FakeFirmwareController
        {
            State = new FirmwareState(true, true, false, "fw-2",
            [
                new FirmwarePreset("fw-2", "呼吸", false, FirmwareColorBehavior.Palette7, true, true, FirmwareDirectionKind.None, "Breathing"),
                new FirmwarePreset("fw-3", "常亮", false, FirmwareColorBehavior.Single, true, false, FirmwareDirectionKind.None, "Always On"),
            ], new FirmwareEffectParams(25, 2, null, [new RgbColor(255, 0, 0)], false)),
        };
        var keyboard = new FakeLightingDevice(firmware);
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
        });
        await server.StartAsync();
        using var http = new HttpClient();
        string presetUrl = server.Url + "/api/firmware/preset";

        async Task<HttpResponseMessage> PostAsync(string? token, string body)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, presetUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (token != null) req.Headers.Add("X-Token", token);
            return await http.SendAsync(req);
        }

        using (var denied = await PostAsync(null, "{\"presetId\":\"fw-2\",\"brightness\":50}"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var ok = await PostAsync("test-token", "{\"presetId\":\"fw-2\",\"brightness\":50,\"speed\":5,\"colors\":[\"#00ff00\"],\"mix\":true}"))
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var last = Assert.IsType<FirmwareEffectParams>(firmware.LastParams);
        Assert.Equal(50, last.Brightness);
        Assert.Equal(5, last.Speed);
        Assert.Equal(new RgbColor(0, 255, 0), Assert.Single(last.Colors!));
        Assert.True(last.Mix);

        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            var current = doc.RootElement.GetProperty("devices")[0].GetProperty("firmware").GetProperty("currentParams");
            Assert.Equal(50, current.GetProperty("brightness").GetInt32());
            Assert.Equal(5, current.GetProperty("speed").GetInt32());
            Assert.Equal(0, current.GetProperty("colors")[0].GetProperty("r").GetInt32());
            Assert.Equal(255, current.GetProperty("colors")[0].GetProperty("g").GetInt32());
            Assert.True(current.GetProperty("mix").GetBoolean());
        }

        using (var badColor = await PostAsync("test-token", "{\"presetId\":\"fw-2\",\"colors\":[\"red\"]}"))
            Assert.Equal(HttpStatusCode.BadRequest, badColor.StatusCode);
        using (var badMix = await PostAsync("test-token", "{\"presetId\":\"fw-2\",\"mix\":\"yes\"}"))
            Assert.Equal(HttpStatusCode.BadRequest, badMix.StatusCode);
        using (var outOfRange = await PostAsync("test-token", "{\"presetId\":\"fw-2\",\"brightness\":150}"))
            Assert.Equal(HttpStatusCode.BadRequest, outOfRange.StatusCode);
        using (var missing = await PostAsync("test-token", "{}"))
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using (var badType = await PostAsync("test-token", "{\"presetId\":\"fw-2\",\"speed\":\"fast\"}"))
            Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);
        firmware.FailPresets.Add("fw-2");
        using (var failed = await PostAsync("test-token", "{\"presetId\":\"fw-2\",\"speed\":5}"))
            Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_HardwareReconnect_TriggersRecoveryAndValidates()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var keyboard = new FakeLightingDevice();
        int recoverCalls = 0;
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
            HardwareRecoverer = _ =>
            {
                Interlocked.Increment(ref recoverCalls);
                return null;
            },
        });
        await server.StartAsync();
        using var http = new HttpClient();
        string url = server.Url + "/api/hardware/reconnect";

        async Task<HttpResponseMessage> PostAsync(string? token, string body)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (token != null) req.Headers.Add("X-Token", token);
            return await http.SendAsync(req);
        }

        using (var denied = await PostAsync(null, "{}"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var missing = await PostAsync("test-token", "{\"deviceKey\":\"hid:NOPE\"}"))
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using (var badJson = await PostAsync("test-token", "{nope"))
            Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);
        using (var ok = await PostAsync("test-token", $"{{\"deviceKey\":\"{keyboard.Key.Value}\"}}"))
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        Assert.True(await WaitUntil(() => Volatile.Read(ref recoverCalls) > 0, 3000));
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwarePreset_SwitchFailure_RollsBackToSoftwareMode()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var (keyboard, firmware) = CreateFirmwareDevice(failedPresets: "fw-2");
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.Equal("fw-3", firmware.State.ActivePreset);

        using var http = new HttpClient();
        using (var req = new HttpRequestMessage(HttpMethod.Post, server.Url + "/api/firmware/preset")
        {
            Content = new StringContent("{\"presetId\":\"fw-2\",\"persist\":false}", Encoding.UTF8, "application/json"),
        })
        {
            req.Headers.Add("X-Token", "test-token");
            using var failed = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
            using var body = JsonDocument.Parse(await failed.Content.ReadAsStringAsync());
            Assert.Equal("switch_failed", body.RootElement.GetProperty("error").GetString());
        }
        Assert.Equal(RunMode.ActiveSoftware, server.Runtime.GetStateSnapshot().RunMode);
        Assert.Equal("fw-3", firmware.State.ActivePreset);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            Assert.Equal("Active", doc.RootElement.GetProperty("global").GetProperty("lifecycle").GetString());
            Assert.Equal("Software", doc.RootElement.GetProperty("devices")[0].GetProperty("state").GetProperty("controlSource").GetString());
            Assert.Equal("fw-3", doc.RootElement.GetProperty("devices")[0].GetProperty("firmware").GetProperty("activePreset").GetString());
        }
        Assert.True(keyboard.HandBackCalls > 0);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwareSave_WritesCustomFrameAndEntersFirmwareMode()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var (keyboard, firmware) = CreateFirmwareDevice();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        using var http = new HttpClient();
        string saveUrl = server.Url + "/api/firmware/save";
        async Task<HttpResponseMessage> PostAsync(string? token, string body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, saveUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (token != null) req.Headers.Add("X-Token", token);
            return await http.SendAsync(req);
        }

        using (var denied = await PostAsync(null, "{\"persist\":true}"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var badJson = await PostAsync("test-token", "{nope"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);
            using var body = JsonDocument.Parse(await badJson.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", body.RootElement.GetProperty("error").GetString());
        }
        using (var badType = await PostAsync("test-token", "{\"persist\":\"yes\"}"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);
            using var body = JsonDocument.Parse(await badType.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", body.RootElement.GetProperty("error").GetString());
        }
        using (var big = await PostAsync("test-token", new string(' ', 16 * 1024 + 1)))
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Equal("fw-3", firmware.State.ActivePreset);

        int savesBefore = keyboard.SaveCalls;
        using (var ok = await PostAsync("test-token", "{\"persist\":true}"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var body = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.GetProperty("persist").GetBoolean());
        }
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Equal("fw-51", firmware.State.ActivePreset);
        Assert.Equal(savesBefore + 1, keyboard.SaveCalls);
        Assert.True(keyboard.LastSavedPersist);
        Assert.Contains(keyboard.LastSavedFrame!, c => c.R != 0 || c.G != 0 || c.B != 0);
        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.Equal("Active", root.GetProperty("global").GetProperty("lifecycle").GetString());
            Assert.Equal("Firmware", root.GetProperty("devices")[0].GetProperty("state").GetProperty("controlSource").GetString());
            Assert.Equal("fw-51", root.GetProperty("devices")[0].GetProperty("firmware").GetProperty("activePreset").GetString());
        }
        int outputsAfterSave = keyboard.SubmitCalls;
        await Task.Delay(300);
        Assert.Equal(outputsAfterSave, keyboard.SubmitCalls);
        Assert.False(keyboard.SoftwareStreaming);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwareSave_AcceptsKeyColorsAndRejectsInvalidArray()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.WithLeds(4);
        var (keyboard, firmware) = CreateFirmwareDevice();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        using var http = new HttpClient();
        string saveUrl = server.Url + "/api/firmware/save";
        async Task<HttpResponseMessage> PostAsync(string body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, saveUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Token", "test-token");
            return await http.SendAsync(req);
        }

        using (var badType = await PostAsync("{\"persist\":false,\"keyColors\":\"#ff0000\"}"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);
            using var body = JsonDocument.Parse(await badType.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", body.RootElement.GetProperty("error").GetString());
        }
        using (var empty = await PostAsync("{\"persist\":false,\"keyColors\":[]}"))
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        using (var badElement = await PostAsync("{\"persist\":false,\"keyColors\":[\"#ff0000\",\"#00ff00\",\"#0000ff\",\"oops\"]}"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badElement.StatusCode);
            using var body = JsonDocument.Parse(await badElement.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", body.RootElement.GetProperty("error").GetString());
        }
        using (var badCount = await PostAsync("{\"persist\":false,\"keyColors\":[\"#ff0000\",\"#00ff00\"]}"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badCount.StatusCode);
            using var body = JsonDocument.Parse(await badCount.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", body.RootElement.GetProperty("error").GetString());
        }
        Assert.Equal(0, keyboard.SaveCalls);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Equal(DeviceControlSource.Software, server.Runtime.GetDeviceState(keyboard.Key.Value)!.ControlSource);

        using (var ok = await PostAsync("{\"persist\":false,\"keyColors\":[\"#ff0000\",{\"r\":0,\"g\":255,\"b\":0},\"#0000ff\",\"#ffffff\"]}"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
        Assert.Equal(1, keyboard.SaveCalls);
        Assert.Equal("fw-51", firmware.State.ActivePreset);
        var frame = keyboard.LastSavedFrame!;
        Assert.Equal(4, frame.Length);
        Assert.True(frame[0].R > 0.5f && frame[0].G < 0.05f && frame[0].B < 0.05f);
        Assert.True(frame[1].G > 0.5f && frame[1].R < 0.05f && frame[1].B < 0.05f);
        Assert.True(frame[2].B > 0.5f && frame[2].R < 0.05f && frame[2].G < 0.05f);
        Assert.True(frame[3].R > 0.5f && frame[3].G > 0.5f && frame[3].B > 0.5f);
        Assert.Equal(DeviceControlSource.Firmware, server.Runtime.GetDeviceState(keyboard.Key.Value)!.ControlSource);
        Assert.False(keyboard.SoftwareStreaming);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwareSave_ValidatesCapabilitiesAndPersist()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        using var http = new HttpClient();
        string saveUrl = server.Url + "/api/firmware/save";
        async Task<HttpResponseMessage> PostAsync(string? token, string body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, saveUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (token != null) req.Headers.Add("X-Token", token);
            return await http.SendAsync(req);
        }
        using (var unavailable = await PostAsync("test-token", "{\"persist\":false}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, unavailable.StatusCode);
            using var body = JsonDocument.Parse(await unavailable.Content.ReadAsStringAsync());
            Assert.Equal("firmware_unavailable", body.RootElement.GetProperty("error").GetString());
        }
        await server.StopAsync();

        var (device, _) = CreateFirmwareDevice(canWritePersist: false, activePreset: "fw-2");
        await using var persistServer = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic(), device),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = TestLayouts.Generic() }],
        });
        await persistServer.StartAsync();
        using (var req = new HttpRequestMessage(HttpMethod.Post, persistServer.Url + "/api/firmware/save")
        {
            Content = new StringContent("{\"persist\":true}", Encoding.UTF8, "application/json"),
        })
        {
            req.Headers.Add("X-Token", "test-token");
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            using var body = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("persist_unavailable", body.RootElement.GetProperty("error").GetString());
        }
        Assert.Equal(0, device.SaveCalls);
        await persistServer.StopAsync();
    }

    [Fact]
    public async Task Runtime_SaveFirmwareFrame_FromFirmwareModeSnapshotsConfiguredSoftwareFrame()
    {
        var (device, _) = CreateFirmwareDevice(activePreset: "fw-2");
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic(), device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = TestLayouts.Generic() }],
        });
        runtime.Start();
        Assert.Equal(FirmwareOperationStatus.Ok, runtime.SwitchFirmwarePreset("fw-2", false));
        Assert.Equal(RunMode.FirmwareNative, runtime.GetStateSnapshot().RunMode);
        Assert.Equal(FirmwareOperationStatus.Ok, runtime.SaveFirmwareFrame(false));
        Assert.Equal(1, device.SaveCalls);
        Assert.NotNull(device.LastSavedFrame);
        Assert.Contains(device.LastSavedFrame!, c => c.R != 0 || c.G != 0 || c.B != 0);
        Assert.False(device.LastSavedPersist);
        Assert.Equal(RunMode.FirmwareNative, runtime.GetStateSnapshot().RunMode);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwarePreset_WithoutHardware_ReturnsConflict()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic()),
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        using var http = new HttpClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, server.Url + "/api/firmware/preset")
        {
            Content = new StringContent("{\"presetId\":\"fw-2\",\"persist\":false}", Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("X-Token", "test-token");
        using var resp = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
        using var body = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("firmware_unavailable", body.RootElement.GetProperty("error").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("message").GetString()));
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_DeviceWithoutFirmware_StreamsButReportsFirmwareUnavailable()
    {
        var device = CreateDevice();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), TestLayouts.Generic(), device),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = TestLayouts.Generic() }],
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => device.SoftwareStreaming && device.SubmitCalls > 0, 2000));
        using var http = new HttpClient();
        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.True(root.GetProperty("devices")[0].GetProperty("attached").GetBoolean());
            Assert.False(root.GetProperty("devices")[0].GetProperty("faulted").GetBoolean());
            Assert.False(root.GetProperty("devices")[0].GetProperty("capabilities").GetProperty("supportsFirmwareRead").GetBoolean());
            Assert.False(root.GetProperty("devices")[0].GetProperty("capabilities").GetProperty("supportsFirmwarePersist").GetBoolean());
        }
        foreach (var (url, body) in new[]
        {
            ("/api/firmware/preset", "{\"presetId\":\"fw-2\",\"persist\":false}"),
            ("/api/firmware/save", "{\"persist\":false}"),
        })
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, server.Url + url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Token", "test-token");
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("firmware_unavailable", doc.RootElement.GetProperty("error").GetString());
        }
        Assert.True(device.SoftwareStreaming);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_Hotkeys_GetPost_ReconfiguresRuntimeAndCallback()
    {
        var source = new FakeAcpiKeyEventSource();
        var received = new List<HotkeyConfig>();
        var layout = TestLayouts.Generic();
        var keyboard = CreateDevice();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
            AcpiKeyEvents = source,
            Hotkeys = new HotkeyConfig
            {
                Enabled = true,
                BrightnessStepPercent = 25,
                Bindings =
                [
                    new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown },
                    new HotkeyBinding { Code = 178, Action = HotkeyAction.BrightnessUp },
                ],
            },
            HotkeysChanged = hk =>
            {
                lock (received) received.Add(hk);
            },
        });
        await server.StartAsync();
        using var http = new HttpClient();

        using (var get = await http.GetAsync(server.Url + "/api/hotkeys"))
        {
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            using var doc = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.True(root.GetProperty("enabled").GetBoolean());
            Assert.Equal(25, root.GetProperty("brightnessStepPercent").GetInt32());
            var bindings = root.GetProperty("bindings");
            Assert.Equal(2, bindings.GetArrayLength());
            Assert.Equal(177, bindings[0].GetProperty("code").GetInt32());
            Assert.Equal("brightnessDown", bindings[0].GetProperty("action").GetString());
            Assert.Equal(178, bindings[1].GetProperty("code").GetInt32());
            Assert.Equal("brightnessUp", bindings[1].GetProperty("action").GetString());
        }

        async Task<HttpResponseMessage> PostAsync(string? token, string body)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, server.Url + "/api/hotkeys")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (token != null) req.Headers.Add("X-Token", token);
            return await http.SendAsync(req);
        }

        using (var denied = await PostAsync(null, "{\"enabled\":true}"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        const string updated = "{\"enabled\":true,\"brightnessStepPercent\":10,\"bindings\":[{\"code\":200,\"action\":\"brightnessDown\"},{\"code\":201,\"action\":\"brightnessUp\"}]}";
        using (var ok = await PostAsync("test-token", updated))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var doc = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
            Assert.Equal(10, doc.RootElement.GetProperty("brightnessStepPercent").GetInt32());
            Assert.Equal(200, doc.RootElement.GetProperty("bindings")[0].GetProperty("code").GetInt32());
            Assert.Equal("brightnessUp", doc.RootElement.GetProperty("bindings")[1].GetProperty("action").GetString());
        }
        Assert.Equal(10, server.Runtime.GetHotkeys().BrightnessStepPercent);
        lock (received)
        {
            Assert.Single(received);
            Assert.Equal(10, received[0].BrightnessStepPercent);
        }

        source.Raise(177);
        Assert.Equal(1.0, server.Runtime.GetStateSnapshot().Brightness, 6);
        source.Raise(200);
        Assert.Equal(0.9, server.Runtime.GetStateSnapshot().Brightness, 6);

        using (var bad = await PostAsync("test-token", "{\"enabled\":true,\"brightnessStepPercent\":10,\"bindings\":[{\"code\":200,\"action\":\"explode\"}]}"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            using var body = JsonDocument.Parse(await bad.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", body.RootElement.GetProperty("error").GetString());
        }
        Assert.Equal(10, server.Runtime.GetHotkeys().BrightnessStepPercent);
        using (var big = await PostAsync("test-token", new string(' ', 16 * 1024 + 1)))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        }

        using (var disabled = await PostAsync("test-token", "{\"enabled\":false,\"brightnessStepPercent\":10,\"bindings\":[{\"code\":200,\"action\":\"brightnessDown\"}]}"))
        {
            Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
            using var doc = JsonDocument.Parse(await disabled.Content.ReadAsStringAsync());
            Assert.False(doc.RootElement.GetProperty("enabled").GetBoolean());
        }
        source.Raise(200);
        Assert.Equal(0.9, server.Runtime.GetStateSnapshot().Brightness, 6);
        lock (received) Assert.Equal(2, received.Count);

        using (var get = await http.GetAsync(server.Url + "/api/hotkeys"))
        {
            using var doc = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
            Assert.False(doc.RootElement.GetProperty("enabled").GetBoolean());
            Assert.Single(doc.RootElement.GetProperty("bindings").EnumerateArray());
        }
        await server.StopAsync();
        Assert.True(source.AllSubscriptionsDisposed);
        Assert.False(source.Disposed);
    }

    [Fact]
    public async Task Server_WebSocket_SendsTypedFramesAndStateDirtyEvent()
    {
        var source = new FakeAcpiKeyEventSource();
        var layout = TestLayouts.Generic();
        var keyboard = CreateDevice();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
            AcpiKeyEvents = source,
            Hotkeys = new HotkeyConfig
            {
                Enabled = true,
                BrightnessStepPercent = 25,
                Bindings =
                [
                    new HotkeyBinding { Code = 177, Action = HotkeyAction.BrightnessDown },
                    new HotkeyBinding { Code = 178, Action = HotkeyAction.BrightnessUp },
                ],
            },
        });
        await server.StartAsync();
        using var ws = new ClientWebSocket();
        string wsUrl = server.Url.Replace("http://", "ws://", StringComparison.Ordinal) + "/ws?token=test-token";
        await ws.ConnectAsync(new Uri(wsUrl), CancellationToken.None);

        byte[] frame = await ReceiveUntilAsync(ws, m => m.Length > 0 && m[0] == 0x01, 3000);
        Assert.Equal(3 + layout.Leds.Length * 3, frame.Length);
        Assert.Equal(0x01, frame[0]);
        Assert.Equal(0, frame[1]);
        Assert.Equal(server.Runtime.TopologyEpoch & 0xFF, frame[2]);

        source.Raise(177);
        Assert.Equal(0.75, server.Runtime.GetStateSnapshot().Brightness, 6);
        byte[] evt = await ReceiveUntilAsync(ws, m =>
        {
            if (m.Length < 2 || m[0] != 0x02) return false;
            string json = Encoding.UTF8.GetString(m, 1, m.Length - 1);
            return json.Contains("\"state-dirty\"", StringComparison.Ordinal);
        }, 3000);
        using (var doc = JsonDocument.Parse(Encoding.UTF8.GetString(evt, 1, evt.Length - 1)))
        {
            Assert.Equal("state-dirty", doc.RootElement.GetProperty("type").GetString());
            Assert.Equal("hotkey", doc.RootElement.GetProperty("reason").GetString());
        }
        ws.Abort();
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_WebSocket_SendsHardwareErrorEvent()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var keyboard = CreateDevice();
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, keyboard),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = keyboard, Layout = layout }],
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        using var ws = new ClientWebSocket();
        string wsUrl = server.Url.Replace("http://", "ws://", StringComparison.Ordinal) + "/ws?token=test-token";
        await ws.ConnectAsync(new Uri(wsUrl), CancellationToken.None);
        byte[] frame = await ReceiveUntilAsync(ws, m => m.Length > 0 && m[0] == 0x01, 3000);
        Assert.Equal(3 + layout.Leds.Length * 3, frame.Length);
        Assert.Equal(0x01, frame[0]);
        Assert.Equal(0, frame[1]);
        Assert.Equal(server.Runtime.TopologyEpoch & 0xFF, frame[2]);

        keyboard.FailWrites = true;
        byte[] evt = await ReceiveUntilAsync(ws, m =>
        {
            if (m.Length < 2 || m[0] != 0x02) return false;
            string json = Encoding.UTF8.GetString(m, 1, m.Length - 1);
            return json.Contains("\"hw-event\"", StringComparison.Ordinal);
        }, 4000);
        using (var doc = JsonDocument.Parse(Encoding.UTF8.GetString(evt, 1, evt.Length - 1)))
        {
            Assert.Equal("hw-event", doc.RootElement.GetProperty("type").GetString());
            Assert.Equal("error", doc.RootElement.GetProperty("level").GetString());
            Assert.Contains("写入失败", doc.RootElement.GetProperty("message").GetString() ?? "");
        }
        ws.Abort();
        await server.StopAsync();
    }

    [Fact]
    public async Task Runtime_StatePersistAsync_CoalescesAndFlushesFinalStateOnStop()
    {
        var layout = TestLayouts.Generic();
        var device = CreateDevice();
        var persisted = new List<LightingStateDocument>();
        var firstEntered = new ManualResetEventSlim(false);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            Log = _ => { },
            StatePersistAsync = async (state, token) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstEntered.Set();
                    await release.Task.WaitAsync(token).ConfigureAwait(false);
                }
                lock (persisted) persisted.Add(state);
            },
        });
        var first = runtime.GetStateSnapshot();
        first.Brightness = 0.4;
        runtime.ApplyState(first);
        Assert.True(firstEntered.Wait(2000));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var second = runtime.GetStateSnapshot();
        second.Brightness = 0.6;
        runtime.ApplyState(second);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 100, $"落盘阻塞时 ApplyState 耗时 {sw.ElapsedMilliseconds}ms");

        var third = runtime.GetStateSnapshot();
        third.Brightness = 0.8;
        runtime.ApplyState(third);
        release.SetResult(true);
        await runtime.StopAsync();
        lock (persisted)
        {
            Assert.NotEmpty(persisted);
            Assert.Equal(0.8, persisted[^1].Devices[device.Key.Value].Brightness, 6);
        }
    }

    [Fact]
    public void HotkeyConfigJson_WriteToStateFile_WritesV2AndRoundTrips()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-hotkey-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var config = new HotkeyConfig
            {
                Enabled = true,
                BrightnessStepPercent = 10,
                Bindings =
                [
                    new HotkeyBinding { Code = 200, Action = HotkeyAction.BrightnessDown },
                    new HotkeyBinding { Code = 201, Action = HotkeyAction.BrightnessUp },
                ],
            };
            var logs = new List<string>();
            string nested = Path.Combine(dir, "sub", "state.json");
            HotkeyConfigJson.WriteHotkeysToStateFile(nested, config, logs.Add);
            Assert.True(File.Exists(nested));
            Assert.False(File.Exists(nested + ".tmp"));
            var read = HotkeyConfigJson.ReadFromStateFile(nested, logs.Add);
            Assert.Equal(10, read.BrightnessStepPercent);
            Assert.Equal(2, read.Bindings!.Count);
            Assert.Equal(200, read.Bindings[0].Code);
            Assert.Equal(HotkeyAction.BrightnessUp, read.Bindings[1].Action);
            using (var doc = JsonDocument.Parse(File.ReadAllText(nested)))
            {
                Assert.Equal(2, doc.RootElement.GetProperty("version").GetInt32());
                Assert.Equal(10, doc.RootElement.GetProperty("global").GetProperty("hotkeys").GetProperty("brightnessStepPercent").GetInt32());
                Assert.Equal("default", doc.RootElement.GetProperty("devices").EnumerateObject().Single().Name);
            }

            string existing = Path.Combine(dir, "existing.json");
            File.WriteAllText(existing, "{\"layoutId\":\"generic\",\"state\":{\"brightness\":0.4,\"layers\":[]}}");
            HotkeyConfigJson.WriteHotkeysToStateFile(existing, config, logs.Add);
            using (var doc = JsonDocument.Parse(File.ReadAllText(existing)))
            {
                var root = doc.RootElement;
                Assert.Equal(2, root.GetProperty("version").GetInt32());
                Assert.Empty(root.GetProperty("devices").EnumerateObject());
                Assert.Equal(10, root.GetProperty("global").GetProperty("hotkeys").GetProperty("brightnessStepPercent").GetInt32());
            }
            var reread = HotkeyConfigJson.ReadFromStateFile(existing);
            Assert.Equal(200, reread.Bindings![0].Code);
            Assert.Equal(HotkeyAction.BrightnessUp, reread.Bindings[1].Action);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1024, true)]
    [InlineData(8080, true)]
    [InlineData(65535, true)]
    [InlineData(-1, false)]
    [InlineData(80, false)]
    [InlineData(1023, false)]
    [InlineData(65536, false)]
    public void PreferredPort_Validation(int port, bool expected)
    {
        Assert.Equal(expected, TopLapRgbServer.IsValidPreferredPort(port));
    }

    [Fact]
    public async Task Server_FallsBackToRandomPort_WhenPreferredPortOccupied()
    {
        using var blocker = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        blocker.Start();
        int occupiedPort = ((System.Net.IPEndPoint)blocker.LocalEndpoint).Port;

        var state = DefaultState.Create();
        state.PreferredPort = occupiedPort;
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(state, TestLayouts.Generic()),
            PreferredPort = occupiedPort,
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();

        Assert.True(server.PortFallback);
        Assert.NotEqual(occupiedPort, server.Port);
        Assert.InRange(server.Port, 1, 65535);
        // 回退只更新 lastUsedPort，不覆盖用户指定的 preferredPort
        var snapshot = server.Runtime.GetStateSnapshot();
        Assert.Equal(occupiedPort, snapshot.PreferredPort);
        Assert.Equal(server.Port, snapshot.LastUsedPort);
    }

    [Fact]
    public async Task Server_ReusesLastUsedPort_WhenPreferredPortUnset()
    {
        var state = DefaultState.Create();
        int firstPort;
        await using (var first = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(state, TestLayouts.Generic()),
            ServeEmbeddedUi = false,
        }))
        {
            await first.StartAsync();
            firstPort = first.Port;
            Assert.Equal(firstPort, first.Runtime.GetGlobalStateSnapshot().LastUsedPort);
            state.LastUsedPort = first.Runtime.GetGlobalStateSnapshot().LastUsedPort;
        }

        await using var second = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(state, TestLayouts.Generic()),
            PreferredPort = 0,
            ServeEmbeddedUi = false,
        });
        await second.StartAsync();
        Assert.Equal(firstPort, second.Port);
        Assert.False(second.PortFallback);
    }

    private static string CalibrationPackageJson(string layoutId, params (string Key, int Offset)[] overrides)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, offset) in overrides) map[key] = offset;
        return CalibrationPackageCodec.Serialize(new CalibrationPackage
        {
            Format = CalibrationPackageFormat.Id,
            Version = CalibrationPackageFormat.Version,
            Source = CalibrationPackageFormat.Source,
            Status = CalibrationPackageFormat.Status,
            LayoutId = layoutId,
            FrameSize = 512,
            SlotStride = 4,
            FirstSlotOffset = 1,
            SlotOverrides = map,
        });
    }

    [Fact]
    public async Task Runtime_CalibrationImport_ValidatesAndAppliesToLocalStore()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            var layout = TestLayouts.Generic();
            var state = StaticLayerState(30, 1);
            var device = new FakeRecoveryLightingDevice();
            var store = new KeyOverrideStore(dir);
            await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
            {
                State = DeviceDocument(state, layout, device),
                Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
                Audio = new StubAudio(),
                Screen = new StubScreen(),
                Telemetry = new StubTelemetry(),
                FrameDemand = () => true,
                KeyOverrideStore = store,
            });
            runtime.Start();
            Assert.True(await WaitUntil(() => device.SubmitCalls > 0, 2000));

            string valid = CalibrationPackageJson(layout.Id, ("Esc", 21), ("A", 57));
            Assert.True(runtime.TryImportCalibration(device.Key.Value, valid, out var outcome, out var status, out string? error), error);
            Assert.Equal(CalibrationOperationStatus.Ok, status);
            Assert.Equal(2, outcome!.ImportedCount);
            Assert.Equal(2, outcome.TotalCount);
            Assert.Equal(21, device.LastOverrides["Esc"]);
            Assert.Equal(57, device.LastOverrides["A"]);
            Assert.Equal(21, store.Load(device.Key)["Esc"]);

            int applyCalls = device.ApplyOverrideCalls;
            string misaligned = CalibrationPackageJson(layout.Id, ("Esc", 22), ("A", 57));
            Assert.False(runtime.TryImportCalibration(device.Key.Value, misaligned, out _, out status, out error));
            Assert.Equal(CalibrationOperationStatus.InvalidInput, status);
            Assert.Contains("未对齐或超出帧范围", error);
            Assert.Equal(applyCalls, device.ApplyOverrideCalls);
            Assert.Equal(21, store.Load(device.Key)["Esc"]);

            string duplicate = CalibrationPackageJson(layout.Id, ("W", 21));
            Assert.False(runtime.TryImportCalibration(device.Key.Value, duplicate, out _, out status, out error));
            Assert.Equal(CalibrationOperationStatus.InvalidInput, status);
            Assert.Contains("重复绑定", error);
            Assert.Equal(2, store.Load(device.Key).Count);
            Assert.Equal(21, store.Load(device.Key)["Esc"]);

            Assert.False(runtime.TryImportCalibration(null, valid, out _, out status, out error));
            Assert.Equal(CalibrationOperationStatus.InvalidInput, status);
            Assert.False(runtime.TryImportCalibration("hid:UNKNOWN:0:0", valid, out _, out status, out error));
            Assert.Equal(CalibrationOperationStatus.DeviceNotFound, status);
            runtime.StopCalibration();
            await runtime.StopAsync();
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Runtime_Calibration_FollowsActualRawInterfaceInsteadOfCapabilityFlag()
    {
        var layout = TestLayouts.Generic();
        var nonRaw = new FakeLightingDevice(key: "hid:FAKE:0001:0:0")
        {
            Capabilities = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsCalibration: true),
        };
        var raw = new FakeRawDevice("hid:FAKE:0002:0:0",
            new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsCalibration: false));
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DocumentForDevices((nonRaw, layout), (raw, layout)),
            Devices =
            [
                new RuntimeDeviceOptions { Device = nonRaw, Layout = layout },
                new RuntimeDeviceOptions { Device = raw, Layout = layout },
            ],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => nonRaw.SubmitCalls > 0 && raw.SubmitCalls > 0, 2000));

        var views = runtime.GetDeviceViews();
        Assert.False(views.Single(v => v.DeviceKey == nonRaw.Key.Value).Capabilities.SupportsCalibration);
        Assert.True(views.Single(v => v.DeviceKey == raw.Key.Value).Capabilities.SupportsCalibration);
        Assert.True(runtime.SupportsCalibration);
        Assert.True(runtime.StartCalibration(KeyCalibrationMode.Check, out _, out string? error), error);
        Assert.Equal(raw.Key.Value, runtime.CalibrationDeviceKey);
        runtime.StopCalibration();

        Assert.False(runtime.StartCalibration(nonRaw.Key.Value, KeyCalibrationMode.Check, out _, out var unsupported, out error));
        Assert.Equal(CalibrationOperationStatus.Unsupported, unsupported);
        string package = CalibrationPackageJson(layout.Id, ("Esc", 21));
        Assert.False(runtime.TryImportCalibration(nonRaw.Key.Value, package, out _, out var importStatus, out error));
        Assert.Equal(CalibrationOperationStatus.Unsupported, importStatus);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_Calibration_RawWriteFailureSurfacesAsWriteFailed()
    {
        var layout = TestLayouts.Generic();
        var state = StaticLayerState(30, 1);
        var device = new FakeRecoveryLightingDevice();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => device.SubmitCalls > 0, 2000));
        Assert.True(runtime.StartCalibration(KeyCalibrationMode.Check, out _, out string? error), error);
        Assert.True(runtime.StepCalibration(device.Key.Value, "to_sweep", "layout", null, null, out var sweep, out var stepStatus, out error), error);
        Assert.Equal(CalibrationOperationStatus.Ok, stepStatus);
        Assert.Equal(KeyCalibrationPhase.Sweep, sweep.Phase);

        device.FailRawWrites = true;
        Assert.False(runtime.StepCalibration(device.Key.Value, "flash", null, null, null, out _, out stepStatus, out error));
        Assert.Equal(CalibrationOperationStatus.WriteFailed, stepStatus);
        Assert.Contains("写入校准帧失败", error);

        device.FailRawWrites = false;
        runtime.StopCalibration();
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_Calibration_DeviceKeyActionsAreIsolatedAndBusyChecked()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-calacts-" + Guid.NewGuid().ToString("N"));
        try
        {
            var layout = TestLayouts.Generic();
            var caps = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsCalibration: true);
            var a = new FakeRawDevice("hid:FAKE:0001:0:0", caps);
            var b = new FakeRawDevice("hid:FAKE:0002:0:0", caps);
            var store = new KeyOverrideStore(dir);
            store.Save(a.Key, new Dictionary<string, int> { ["Esc"] = 21 });
            store.Save(b.Key, new Dictionary<string, int> { ["Esc"] = 25 });
            await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
            {
                State = DocumentForDevices((a, layout), (b, layout)),
                Devices =
                [
                    new RuntimeDeviceOptions { Device = a, Layout = layout },
                    new RuntimeDeviceOptions { Device = b, Layout = layout },
                ],
                Audio = new StubAudio(),
                Screen = new StubScreen(),
                Telemetry = new StubTelemetry(),
                FrameDemand = () => true,
                KeyOverrideStore = store,
            });
            runtime.Start();
            Assert.True(await WaitUntil(() => a.SubmitCalls > 0 && b.SubmitCalls > 0, 2000));
            Assert.True(runtime.StartCalibration(a.Key.Value, KeyCalibrationMode.Check, out _, out var startStatus, out string? error), error);
            Assert.Equal(CalibrationOperationStatus.Ok, startStatus);

            int bApply = b.OverrideApplyCalls;
            Assert.False(runtime.ApplyCalibrationOverrides(b.Key.Value, out _, out error));
            Assert.Contains("其他设备正在进行校准", error);
            Assert.Equal(bApply, b.OverrideApplyCalls);
            Assert.False(runtime.RestoreDefaultKeyMapping(b.Key.Value, out _, out error));
            Assert.Contains("其他设备正在进行校准", error);
            Assert.Equal(25, store.Load(b.Key)["Esc"]);
            Assert.False(runtime.ApplyCalibrationOverrides("hid:UNKNOWN:0:0", out _, out error));
            Assert.Contains("未找到指定设备", error);

            Assert.True(runtime.ApplyCalibrationOverrides(a.Key.Value, out _, out error), error);
            Assert.Equal(21, a.LastOverrides["Esc"]);
            Assert.Equal(21, store.Load(a.Key)["Esc"]);
            Assert.False(runtime.RestoreDefaultKeyMapping(b.Key.Value, out _, out error));
            Assert.True(runtime.RestoreDefaultKeyMapping(a.Key.Value, out _, out error), error);
            Assert.Empty(store.Load(a.Key));
            Assert.Equal(25, store.Load(b.Key)["Esc"]);
            Assert.Equal(bApply, b.OverrideApplyCalls);
            runtime.StopCalibration();
            await runtime.StopAsync();
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Server_CalibrationImport_ValidatesPersistsAndMapsErrors()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-srvimport-" + Guid.NewGuid().ToString("N"));
        try
        {
            var layout = TestLayouts.Generic();
            var device = new FakeRawDevice("hid:FAKE:0001:0:0",
                new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsCalibration: true));
            var store = new KeyOverrideStore(dir);
            await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
            {
                State = DocumentForDevices((device, layout)),
                Token = "test-token",
                ServeEmbeddedUi = false,
                Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
                KeyOverrideStore = store,
            });
            await server.StartAsync();
            using var http = new HttpClient();
            string url = server.Url + "/api/calibration/import";

            string valid = CalibrationPackageJson(layout.Id, ("Esc", 21), ("A", 57));
            string validBody = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["calibrationJson"] = valid,
                ["deviceKey"] = device.Key.Value,
            });
            using (var resp = await PostJsonAsync(http, url, "test-token", validBody))
            {
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                Assert.Equal(2, doc.RootElement.GetProperty("importedCount").GetInt32());
                Assert.Equal(2, doc.RootElement.GetProperty("totalCount").GetInt32());
                var ev = doc.RootElement.GetProperty("event");
                Assert.Equal("cal_event", ev.GetProperty("type").GetString());
                Assert.Equal(device.Key.Value, ev.GetProperty("deviceKey").GetString());
            }
            Assert.Equal(21, device.LastOverrides["Esc"]);
            Assert.Equal(21, store.Load(device.Key)["Esc"]);

            string invalid = CalibrationPackageJson(layout.Id, ("Esc", 22));
            string invalidBody = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["calibrationJson"] = invalid,
                ["deviceKey"] = device.Key.Value,
            });
            using (var resp = await PostJsonAsync(http, url, "test-token", invalidBody))
            {
                Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
                using var err = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                Assert.Equal("calibration_import_invalid", err.RootElement.GetProperty("error").GetString());
            }
            Assert.Equal(21, store.Load(device.Key)["Esc"]);

            using (var resp = await PostJsonAsync(http, url, "test-token", $"{{\"deviceKey\":\"{device.Key.Value}\"}}"))
            {
                Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
                using var err = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                Assert.Equal("calibration_import_invalid", err.RootElement.GetProperty("error").GetString());
            }

            string unknownBody = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["calibrationJson"] = valid,
                ["deviceKey"] = "hid:UNKNOWN:0:0",
            });
            using (var resp = await PostJsonAsync(http, url, "test-token", unknownBody))
            {
                Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
                using var err = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                Assert.Equal("device_not_found", err.RootElement.GetProperty("error").GetString());
            }
            await server.StopAsync();
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Server_Calibration_RawWriteFailureReturnsConflict()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeRawDevice("hid:FAKE:0001:0:0",
            new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsCalibration: true));
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DocumentForDevices((device, layout)),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
        });
        await server.StartAsync();
        using var http = new HttpClient();
        string key = device.Key.Value;
        string startUrl = server.Url + "/api/calibration/start";
        string stepUrl = server.Url + "/api/calibration/step";
        using (var resp = await PostJsonAsync(http, startUrl, "test-token",
            JsonSerializer.Serialize(new Dictionary<string, object?> { ["mode"] = "check", ["deviceKey"] = key })))
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using (var resp = await PostJsonAsync(http, stepUrl, "test-token",
            JsonSerializer.Serialize(new Dictionary<string, object?> { ["action"] = "to_sweep", ["mode"] = "layout", ["deviceKey"] = key })))
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        device.FailRawWrites = true;
        using (var resp = await PostJsonAsync(http, stepUrl, "test-token",
            JsonSerializer.Serialize(new Dictionary<string, object?> { ["action"] = "flash", ["deviceKey"] = key })))
        {
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            using var err = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("calibration_write_failed", err.RootElement.GetProperty("error").GetString());
        }
        await server.StopAsync();
    }

    private static LightingStateDocument DocumentForDevices(params (ILightingDevice Device, KeyboardLayout Layout)[] devices)
    {
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0 } };
        foreach (var (device, layout) in devices)
        {
            doc.Devices[device.Key.Value] = new DeviceLightingState
            {
                LayoutId = layout.Id,
                SyncMode = "independent",
                CoordRect = new CoordRect(),
                Brightness = 1,
                Layers = DefaultState.Create().Layers,
            };
        }
        return doc;
    }

    private static async Task<HttpResponseMessage> PostJsonAsync(HttpClient http, string url, string? token, string body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (token != null) req.Headers.Add("X-Token", token);
        return await http.SendAsync(req);
    }

    private static async Task<ClientWebSocket> ConnectWsAsync(TopLapRgbServer server, string token = "test-token")
    {
        var ws = new ClientWebSocket();
        string url = server.Url.Replace("http://", "ws://", StringComparison.Ordinal) + "/ws?token=" + token;
        await ws.ConnectAsync(new Uri(url), CancellationToken.None);
        return ws;
    }

    private static JsonDocument ParseWsEvent(byte[] message)
    {
        Assert.Equal(0x02, message[0]);
        return JsonDocument.Parse(Encoding.UTF8.GetString(message, 1, message.Length - 1));
    }

    private static bool IsWsEvent(byte[] message, string type) =>
        message.Length >= 2 && message[0] == 0x02
        && Encoding.UTF8.GetString(message, 1, message.Length - 1).Contains($"\"{type}\"", StringComparison.Ordinal);

    [Fact]
    public async Task Server_StartupEndpoint_ReportsAndTogglesInjectedRegistration()
    {
        var layout = TestLayouts.Generic();
        bool enabled = false;
        int writes = 0;
        await using (var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout),
            Token = "test-token",
            ServeEmbeddedUi = false,
            StartupEnabled = () => enabled,
            SetStartup = value =>
            {
                writes++;
                enabled = value;
                return true;
            },
        }))
        {
            await server.StartAsync();
            using var http = new HttpClient();
            using (var get = await http.GetAsync(server.Url + "/api/startup"))
            {
                Assert.Equal(HttpStatusCode.OK, get.StatusCode);
                using var doc = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
                Assert.True(doc.RootElement.GetProperty("supported").GetBoolean());
                Assert.False(doc.RootElement.GetProperty("enabled").GetBoolean());
            }
            using (var post = await PostJsonAsync(http, server.Url + "/api/startup", "test-token", "{\"enabled\":true}"))
            {
                Assert.Equal(HttpStatusCode.OK, post.StatusCode);
                using var doc = JsonDocument.Parse(await post.Content.ReadAsStringAsync());
                Assert.True(doc.RootElement.GetProperty("enabled").GetBoolean());
            }
            Assert.Equal(1, writes);
            Assert.True(enabled);
            using (var forbidden = await PostJsonAsync(http, server.Url + "/api/startup", "wrong", "{\"enabled\":false}"))
                Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.True(enabled);
            await server.StopAsync();
        }

        await using (var unsupported = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DeviceDocument(DefaultState.Create(), layout),
            Token = "test-token",
            ServeEmbeddedUi = false,
        }))
        {
            await unsupported.StartAsync();
            using var http = new HttpClient();
            using (var get = await http.GetAsync(unsupported.Url + "/api/startup"))
            {
                Assert.Equal(HttpStatusCode.OK, get.StatusCode);
                using var doc = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
                Assert.False(doc.RootElement.GetProperty("supported").GetBoolean());
                Assert.False(doc.RootElement.GetProperty("enabled").GetBoolean());
            }
            using (var post = await PostJsonAsync(http, unsupported.Url + "/api/startup", "test-token", "{\"enabled\":true}"))
                Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
            await unsupported.StopAsync();
        }
    }

    [Fact]
    public async Task Server_StateApi_GlobalIgnoresBrightnessAndDeviceStateRequiresEncodedKnownKey()
    {
        var layout = TestLayouts.Generic();
        var a = new FakeLightingDevice(key: "hid:FAKE:0001:0:0");
        var b = new FakeLightingDevice(key: "hid:FAKE:0002:0:0");
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DocumentForDevices((a, layout), (b, layout)),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices =
            [
                new RuntimeDeviceOptions { Device = a, Layout = layout },
                new RuntimeDeviceOptions { Device = b, Layout = layout },
            ],
        });
        await server.StartAsync();
        using var http = new HttpClient();

        using (var resp = await PostJsonAsync(http, server.Url + "/api/state/global", "test-token",
            "{\"masterBrightness\":45,\"brightness\":0.2,\"lastUsedPort\":65000,\"powerEnv\":\"DC\"}"))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }
        var global = server.Runtime.GetGlobalStateSnapshot();
        Assert.Equal(45, global.MasterBrightness);
        Assert.Equal(server.Port, global.LastUsedPort);
        Assert.Equal(1, server.Runtime.GetDeviceState(a.Key.Value)!.Brightness, 6);
        Assert.Equal(1, server.Runtime.GetDeviceState(b.Key.Value)!.Brightness, 6);

        string encoded = Uri.EscapeDataString(b.Key.Value);
        string body = "{\"layoutId\":\"evil\",\"syncMode\":\"linked\",\"coordRect\":{\"x\":0.1,\"y\":0.2,\"w\":0.5,\"h\":0.5},"
            + "\"brightness\":0.4,\"layers\":[{\"id\":\"l1\",\"effect\":\"static\",\"visible\":true}],\"hwCap\":\"OneZone\"}";
        using (var resp = await PostJsonAsync(http, server.Url + "/api/devices/" + encoded + "/state", "test-token", body))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }
        var stateB = server.Runtime.GetDeviceState(b.Key.Value)!;
        Assert.Equal(0.4, stateB.Brightness, 6);
        Assert.Equal("linked", stateB.SyncMode);
        Assert.Equal(0.1f, stateB.CoordRect.X);
        Assert.Equal(layout.Id, stateB.LayoutId);
        Assert.Equal(1, server.Runtime.GetDeviceState(a.Key.Value)!.Brightness, 6);
        Assert.Equal("independent", server.Runtime.GetDeviceState(a.Key.Value)!.SyncMode);

        using (var resp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var bView = doc.RootElement.GetProperty("devices").EnumerateArray()
                .First(d => d.GetProperty("deviceKey").GetString() == b.Key.Value);
            Assert.Equal("PerKey", bView.GetProperty("capabilities").GetProperty("primary").GetString());
            Assert.Equal(layout.Id, bView.GetProperty("state").GetProperty("layoutId").GetString());
        }

        string unknown = Uri.EscapeDataString("hid:FAKE:9999:0:0");
        using (var resp = await PostJsonAsync(http, server.Url + "/api/devices/" + unknown + "/state", "test-token", "{\"brightness\":0.5}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("device_not_found", doc.RootElement.GetProperty("error").GetString());
        }
        using (var resp = await PostJsonAsync(http, server.Url + "/api/devices/" + encoded + "/state", "wrong", "{\"brightness\":0.5}"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwareEndpoints_RespectDeviceKeyAndRejectUnknown()
    {
        var layout = TestLayouts.Generic();
        var (keyboard, firmware) = CreateFirmwareDevice();
        var noFirmware = new FakeLightingDevice(key: "hid:FAKE:0002:0:0");
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DocumentForDevices((keyboard, layout), (noFirmware, layout)),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices =
            [
                new RuntimeDeviceOptions { Device = keyboard, Layout = layout },
                new RuntimeDeviceOptions { Device = noFirmware, Layout = layout },
            ],
        });
        await server.StartAsync();
        using var http = new HttpClient();
        string presetUrl = server.Url + "/api/firmware/preset";
        string saveUrl = server.Url + "/api/firmware/save";
        string fwKey = keyboard.Key.Value;
        string noFwKey = noFirmware.Key.Value;

        using (var resp = await PostJsonAsync(http, presetUrl, "test-token", $"{{\"presetId\":\"fw-2\",\"persist\":false,\"deviceKey\":\"{noFwKey}\"}}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("firmware_unavailable", doc.RootElement.GetProperty("error").GetString());
        }
        using (var resp = await PostJsonAsync(http, presetUrl, "test-token", "{\"presetId\":\"fw-2\",\"persist\":false,\"deviceKey\":\"hid:FAKE:9999:0:0\"}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("device_not_found", doc.RootElement.GetProperty("error").GetString());
        }
        using (var resp = await PostJsonAsync(http, presetUrl, "test-token", "{\"presetId\":\"fw-2\",\"deviceKey\":123}"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("invalid_request", doc.RootElement.GetProperty("error").GetString());
        }
        using (var resp = await PostJsonAsync(http, presetUrl, "test-token", $"{{\"presetId\":\"fw-2\",\"persist\":false,\"deviceKey\":\"{fwKey}\"}}"))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }
        Assert.Equal("fw-2", firmware.State.ActivePreset);

        using (var resp = await PostJsonAsync(http, saveUrl, "test-token", $"{{\"persist\":false,\"deviceKey\":\"{noFwKey}\"}}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("firmware_unavailable", doc.RootElement.GetProperty("error").GetString());
        }
        using (var resp = await PostJsonAsync(http, saveUrl, "test-token", "{\"persist\":false,\"deviceKey\":\"hid:FAKE:9999:0:0\"}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("device_not_found", doc.RootElement.GetProperty("error").GetString());
        }
        using (var resp = await PostJsonAsync(http, saveUrl, "test-token", $"{{\"persist\":false,\"deviceKey\":\"{fwKey}\"}}"))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }
        Assert.Equal(1, keyboard.SaveCalls);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_Calibration_DeviceKeyRoutingBusyAndCalEvent()
    {
        var layout = TestLayouts.Generic();
        var caps = new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsCalibration: true);
        var a = new FakeRawDevice("hid:FAKE:0001:0:0", caps);
        var b = new FakeRawDevice("hid:FAKE:0002:0:0", caps);
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DocumentForDevices((a, layout), (b, layout)),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices =
            [
                new RuntimeDeviceOptions { Device = a, Layout = layout },
                new RuntimeDeviceOptions { Device = b, Layout = layout },
            ],
        });
        await server.StartAsync();
        using var ws = await ConnectWsAsync(server);
        using var http = new HttpClient();
        string startUrl = server.Url + "/api/calibration/start";
        string stepUrl = server.Url + "/api/calibration/step";
        string stopUrl = server.Url + "/api/calibration/stop";
        string keyA = a.Key.Value;
        string keyB = b.Key.Value;

        using (var resp = await PostJsonAsync(http, startUrl, "test-token", "{\"mode\":\"check\",\"deviceKey\":\"hid:FAKE:9999:0:0\"}"))
            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
        using (var resp = await PostJsonAsync(http, startUrl, "test-token", $"{{\"mode\":\"check\",\"deviceKey\":\"{keyA}\"}}"))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("cal_event", doc.RootElement.GetProperty("type").GetString());
            Assert.Equal(keyA, doc.RootElement.GetProperty("deviceKey").GetString());
        }
        byte[] calEvt = await ReceiveUntilAsync(ws, m =>
        {
            if (m.Length < 2 || m[0] != 0x02) return false;
            string json = Encoding.UTF8.GetString(m, 1, m.Length - 1);
            return json.Contains("\"cal_event\"", StringComparison.Ordinal);
        }, 3000);
        using (var doc = ParseWsEvent(calEvt))
        {
            Assert.Equal("cal_event", doc.RootElement.GetProperty("type").GetString());
            Assert.Equal(keyA, doc.RootElement.GetProperty("deviceKey").GetString());
        }
        using (var resp = await PostJsonAsync(http, startUrl, "test-token", $"{{\"mode\":\"check\",\"deviceKey\":\"{keyB}\"}}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("calibration_busy", doc.RootElement.GetProperty("error").GetString());
        }
        using (var resp = await PostJsonAsync(http, stepUrl, "test-token", "{\"action\":\"flash\",\"deviceKey\":\"hid:FAKE:9999:0:0\"}"))
            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
        using (var resp = await PostJsonAsync(http, stepUrl, "test-token", $"{{\"action\":\"flash\",\"deviceKey\":\"{keyB}\"}}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("calibration_busy", doc.RootElement.GetProperty("error").GetString());
        }
        using (var resp = await PostJsonAsync(http, stepUrl, "test-token", $"{{\"action\":\"pause_capture\",\"deviceKey\":\"{keyA}\"}}"))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal(keyA, doc.RootElement.GetProperty("deviceKey").GetString());
        }
        using (var resp = await PostJsonAsync(http, stopUrl, "test-token", $"{{\"deviceKey\":\"{keyB}\"}}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("calibration_busy", doc.RootElement.GetProperty("error").GetString());
        }
        using (var resp = await PostJsonAsync(http, stopUrl, "test-token", $"{{\"deviceKey\":\"{keyA}\"}}"))
        {
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal(keyA, doc.RootElement.GetProperty("deviceKey").GetString());
        }
        ws.Abort();
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_AttachDevice_BroadcastsTopologyChangeAndDeviceState()
    {
        var layout = TestLayouts.Generic();
        var first = new FakeLightingDevice(key: "hid:FAKE:0001:0:0");
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DocumentForDevices((first, layout)),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = first, Layout = layout }],
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => first.SubmitCalls > 0, 2000));
        using var ws = await ConnectWsAsync(server);
        await ReceiveUntilAsync(ws, m => m.Length > 0 && m[0] == 0x01, 3000);
        int epoch0 = server.Runtime.TopologyEpoch;
        var second = new FakeLightingDevice(key: "hid:FAKE:0002:0:0");
        Assert.True(server.Runtime.AttachDevice(second, layout));

        byte[] changed = await ReceiveUntilAsync(ws, m =>
        {
            if (m.Length < 2 || m[0] != 0x02) return false;
            return Encoding.UTF8.GetString(m, 1, m.Length - 1).Contains("\"devices-changed\"", StringComparison.Ordinal);
        }, 3000);
        using (var doc = ParseWsEvent(changed))
        {
            Assert.Equal("devices-changed", doc.RootElement.GetProperty("type").GetString());
            int epoch = doc.RootElement.GetProperty("topologyEpoch").GetInt32();
            Assert.Equal((epoch0 + 1) & 0xFF, epoch);
            Assert.Equal(server.Runtime.TopologyEpoch, epoch);
        }
        byte[] stateEvt = await ReceiveUntilAsync(ws, m =>
        {
            if (m.Length < 2 || m[0] != 0x02) return false;
            return Encoding.UTF8.GetString(m, 1, m.Length - 1).Contains("\"device-state\"", StringComparison.Ordinal);
        }, 3000);
        using (var doc = ParseWsEvent(stateEvt))
        {
            Assert.Equal("device-state", doc.RootElement.GetProperty("type").GetString());
            Assert.Equal(second.Key.Value, doc.RootElement.GetProperty("deviceKey").GetString());
            Assert.True(doc.RootElement.GetProperty("attached").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("faulted").GetBoolean());
            Assert.Equal("attached", doc.RootElement.GetProperty("reason").GetString());
        }
        byte[] newFrame = await ReceiveUntilAsync(ws, m => m.Length >= 3 && m[0] == 0x01 && m[1] == 1, 3000);
        Assert.Equal(3 + layout.Leds.Length * 3, newFrame.Length);
        Assert.Equal(server.Runtime.TopologyEpoch & 0xFF, newFrame[2]);
        Assert.Equal(2, server.Runtime.GetDeviceViews().Count);
        ws.Abort();
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FaultedDevice_IsolatedAndRecoversWithoutTopologyChange()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var primary = new FakeLightingDevice(key: "hid:FAKE:0001:0:0");
        var aux = new FakeLightingDevice(key: "hid:FAKE:0002:0:0");
        int recoverCalls = 0;
        FakeLightingDevice? recovered = null;
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = DocumentForDevices((primary, layout), (aux, layout)),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices =
            [
                new RuntimeDeviceOptions { Device = primary, Layout = layout },
                new RuntimeDeviceOptions { Device = aux, Layout = layout },
            ],
            HardwareRecoverer = failed =>
            {
                Interlocked.Increment(ref recoverCalls);
                recovered = new FakeLightingDevice(key: failed.Key.Value);
                return new HardwareRecoveryResult(recovered);
            },
        });
        server.Runtime.RecoveryDelay = (_, t) => Task.Delay(80, t);
        await server.StartAsync();
        Assert.True(await WaitUntil(() => primary.SubmitCalls > 0 && aux.SubmitCalls > 0, 2000));
        using var ws = await ConnectWsAsync(server);
        await ReceiveUntilAsync(ws, m => m.Length > 1 && m[0] == 0x01 && m[1] == 1, 3000);
        int epoch0 = server.Runtime.TopologyEpoch;
        int auxBefore = aux.SubmitCalls;

        primary.FailWrites = true;
        byte[] faultEvt = await ReceiveUntilAsync(ws, m =>
        {
            if (m.Length < 2 || m[0] != 0x02) return false;
            string json = Encoding.UTF8.GetString(m, 1, m.Length - 1);
            return json.Contains("\"device-state\"", StringComparison.Ordinal)
                && json.Contains(primary.Key.Value, StringComparison.Ordinal)
                && json.Contains("\"reason\":\"faulted\"", StringComparison.Ordinal);
        }, 4000);
        using (var doc = ParseWsEvent(faultEvt))
        {
            Assert.Equal("device-state", doc.RootElement.GetProperty("type").GetString());
            Assert.Equal(primary.Key.Value, doc.RootElement.GetProperty("deviceKey").GetString());
            Assert.True(doc.RootElement.GetProperty("faulted").GetBoolean());
            Assert.Equal("faulted", doc.RootElement.GetProperty("reason").GetString());
        }
        Assert.Equal(epoch0, server.Runtime.TopologyEpoch);
        Assert.True(await WaitUntil(() => aux.SubmitCalls > auxBefore, 2000));

        byte[] recoveredEvt = await ReceiveUntilAsync(ws, m =>
        {
            if (m.Length < 2 || m[0] != 0x02) return false;
            string json = Encoding.UTF8.GetString(m, 1, m.Length - 1);
            return json.Contains("\"device-state\"", StringComparison.Ordinal)
                && json.Contains(primary.Key.Value, StringComparison.Ordinal)
                && json.Contains("\"reason\":\"recovered\"", StringComparison.Ordinal);
        }, 4000);
        using (var doc = ParseWsEvent(recoveredEvt))
        {
            Assert.Equal(primary.Key.Value, doc.RootElement.GetProperty("deviceKey").GetString());
            Assert.True(doc.RootElement.GetProperty("attached").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("faulted").GetBoolean());
            Assert.Equal("recovered", doc.RootElement.GetProperty("reason").GetString());
        }
        Assert.Equal(epoch0, server.Runtime.TopologyEpoch);
        Assert.True(await WaitUntil(() => Volatile.Read(ref recoverCalls) == 1
            && recovered is { SubmitCalls: > 0 }, 3000));
        var views = server.Runtime.GetDeviceViews();
        Assert.Equal(2, views.Count);
        Assert.True(views[0].Attached);
        Assert.False(views[0].Faulted);
        ws.Abort();
        await server.StopAsync();
    }

    [Fact]
    public async Task FakeDevices_AuxLight_StartsWithoutPrimaryAndRendersZones()
    {
        var layout = TestLayouts.WithLeds(20);
        var aux = new FakeLightingDevice(key: "ec:FAKE:lightbar:0")
        {
            Capabilities = new DeviceCapabilities(HwCapability.None, 20, DeviceFormFactor.LightBar),
        };
        var doc = DocumentForDevices((aux, layout));
        doc.Devices[aux.Key.Value].Layers =
        [
            new LayerState { Id = "l1", Effect = "static-solid", Visible = true, Params = new Dictionary<string, string> { ["color"] = "#ffffff" } },
        ];
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            State = doc,
            Token = "test-token",
            ServeEmbeddedUi = false,
            Devices = [new RuntimeDeviceOptions { Device = aux, Layout = layout }],
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => aux.SoftwareStreaming && aux.SubmitCalls > 0, 2000));
        Assert.Equal(20, aux.LastSubmittedFrame!.Length);

        using var http = new HttpClient();
        using (var resp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var state = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var device = state.RootElement.GetProperty("devices")[0];
            var caps = device.GetProperty("capabilities");
            Assert.Equal("None", caps.GetProperty("primary").GetString());
            Assert.Equal(20, caps.GetProperty("zoneCount").GetInt32());
            Assert.Equal("LightBar", caps.GetProperty("formFactor").GetString());
            Assert.Equal(1f, caps.GetProperty("defaultCoordRect").GetProperty("w").GetSingle());
            Assert.Equal(aux.Key.Value, caps.GetProperty("defaultName").GetString());
            Assert.Contains("static-solid", caps.GetProperty("supportedEffects").EnumerateArray().Select(e => e.GetString()).ToArray());
            Assert.False(caps.GetProperty("supportsFirmwareRead").GetBoolean());
            Assert.False(caps.GetProperty("supportsCalibration").GetBoolean());
        }
        using var ws = await ConnectWsAsync(server);
        byte[] frame = await ReceiveUntilAsync(ws, m => m.Length > 0 && m[0] == 0x01, 3000);
        Assert.Equal(3 + 20 * 3, frame.Length);
        Assert.Equal(0, frame[1]);

        using (var resp = await PostJsonAsync(http, server.Url + "/api/firmware/preset", "test-token", "{\"presetId\":\"fw-2\",\"persist\":false}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            using var err = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("firmware_unavailable", err.RootElement.GetProperty("error").GetString());
        }
        using (var resp = await PostJsonAsync(http, server.Url + "/api/calibration/start", "test-token", "{\"mode\":\"check\"}"))
        {
            Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            using var err = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("calibration_unavailable", err.RootElement.GetProperty("error").GetString());
        }
        ws.Abort();
        await server.StopAsync();
    }

    [Fact]
    public async Task Runtime_DefaultDeviceState_ClaimedByPrimaryAndRemoved()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice(key: "hid:FAKE:0001:0:0");
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0 } };
        doc.Devices["default"] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            Brightness = 0.42,
            TargetFps = 20,
            Layers = DefaultState.Create().Layers,
        };
        LightingStateDocument? persisted = null;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            StatePersistAsync = (d, _) =>
            {
                persisted = d;
                return Task.CompletedTask;
            },
        });
        Assert.Equal(0.42, runtime.GetDeviceState(device.Key.Value)!.Brightness, 6);
        Assert.True(runtime.ApplyDeviceState(device.Key.Value, new DeviceLightingState
        {
            Brightness = 0.5,
            Layers = DefaultState.Create().Layers,
        }));
        await runtime.StopAsync();
        Assert.NotNull(persisted);
        Assert.True(persisted!.Devices.ContainsKey(device.Key.Value));
        Assert.False(persisted.Devices.ContainsKey("default"));
        Assert.Equal(0.5, persisted.Devices[device.Key.Value].Brightness, 6);
    }

    [Fact]
    public async Task Runtime_VirtualCanvasSlot_RendersWithoutHardware()
    {
        var layout = TestLayouts.Generic();
        var doc = new LightingStateDocument { Global = new GlobalLightingState { WakeFadeSeconds = 0 } };
        doc.Devices["default"] = new DeviceLightingState
        {
            LayoutId = layout.Id,
            Brightness = 0.5,
            Layers = DefaultState.Create().Layers,
        };
        int frames = 0;
        int lastLen = 0;
        int lastDev = -1;
        int lastEpoch = -1;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = doc,
            Devices = [new RuntimeDeviceOptions { Device = null, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
        });
        runtime.FrameRendered += (dev, epoch, frame) =>
        {
            if (dev != 0) return;
            Interlocked.Increment(ref frames);
            lastDev = dev;
            lastLen = frame.Length;
            lastEpoch = epoch;
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > 0, 2000));
        Assert.Equal(0, lastDev);
        Assert.Equal(layout.Leds.Length, lastLen);
        Assert.Equal(runtime.TopologyEpoch & 0xFF, lastEpoch);
        Assert.Equal(HwCapability.None, runtime.GetStateSnapshot().HwCap);
        Assert.Equal(0.5, runtime.GetStateSnapshot().Brightness, 6);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task FakeDevices_SecondKeyboard_IsolatesLayoutsOverridesAndState()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-g4-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var layoutA = TestLayouts.Generic();
            var layoutB = TestLayouts.WithLeds(8);
            var a = new FakeRawDevice("hid:FAKE:0001:0:0",
                new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsCalibration: true));
            var b = new FakeRawDevice("hid:FAKE:0002:0:0",
                new DeviceCapabilities(HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsCalibration: true));
            var store = new KeyOverrideStore(dir);
            store.Save(a.Key, new Dictionary<string, int> { ["Esc"] = 111 });
            store.Save(b.Key, new Dictionary<string, int> { ["Esc"] = 222 });
            await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
            {
                State = DocumentForDevices((a, layoutA), (b, layoutB)),
                Devices =
                [
                    new RuntimeDeviceOptions { Device = a, Layout = layoutA },
                    new RuntimeDeviceOptions { Device = b, Layout = layoutB },
                ],
                KeyOverrideStore = store,
                Audio = new StubAudio(),
                Screen = new StubScreen(),
                Telemetry = new StubTelemetry(),
                FrameDemand = () => true,
            });
            int[] lengths = [0, 0];
            runtime.FrameRendered += (idx, _, frame) =>
            {
                if ((uint)idx < 2) Volatile.Write(ref lengths[idx], frame.Length);
            };
            runtime.Start();
            Assert.True(await WaitUntil(() => Volatile.Read(ref lengths[0]) > 0 && Volatile.Read(ref lengths[1]) > 0, 2000));
            Assert.Equal(layoutA.Leds.Length, Volatile.Read(ref lengths[0]));
            Assert.Equal(layoutB.Leds.Length, Volatile.Read(ref lengths[1]));
            Assert.Equal(layoutA.Id, runtime.GetDeviceViews()[0].Layout.Id);
            Assert.Equal(layoutB.Id, runtime.GetDeviceViews()[1].Layout.Id);

            Assert.True(runtime.StartCalibration(a.Key.Value, KeyCalibrationMode.Check, out _, out var startA, out string? errA), errA);
            Assert.Equal(CalibrationOperationStatus.Ok, startA);
            Assert.True(runtime.StepCalibration(a.Key.Value, "pause_capture", null, null, null, out var evA, out var stepA, out string? stepErrA), stepErrA);
            Assert.Equal(CalibrationOperationStatus.Ok, stepA);
            Assert.Equal(111, evA.LocalOverrides!["Esc"]);
            Assert.True(runtime.StopCalibration(a.Key.Value, out _, out var stopA, out string? stopErrA), stopErrA);
            Assert.Equal(CalibrationOperationStatus.Ok, stopA);

            Assert.True(runtime.StartCalibration(b.Key.Value, KeyCalibrationMode.Check, out _, out var startB, out string? errB), errB);
            Assert.Equal(CalibrationOperationStatus.Ok, startB);
            Assert.True(runtime.StepCalibration(b.Key.Value, "pause_capture", null, null, null, out var evB, out _, out string? stepErrB), stepErrB);
            Assert.Equal(222, evB.LocalOverrides!["Esc"]);
            Assert.True(runtime.StopCalibration(b.Key.Value, out _, out _, out _));

            Assert.True(runtime.ApplyDeviceState(b.Key.Value, new DeviceLightingState
            {
                SyncMode = "linked",
                Brightness = 0.3,
                Layers = [new LayerState { Id = "l1", Effect = "static-solid", Visible = true }],
            }));
            Assert.Equal(0.3, runtime.GetDeviceState(b.Key.Value)!.Brightness, 6);
            Assert.Equal("linked", runtime.GetDeviceState(b.Key.Value)!.SyncMode);
            Assert.Equal(1, runtime.GetDeviceState(a.Key.Value)!.Brightness, 6);
            Assert.Equal("independent", runtime.GetDeviceState(a.Key.Value)!.SyncMode);
            await runtime.StopAsync();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void AssertLayersEqual(LightingState expected, LightingState actual)
    {
        Assert.Equal(expected.Brightness, actual.Brightness, 6);
        Assert.Equal(expected.Layers.Count, actual.Layers.Count);
        for (int i = 0; i < expected.Layers.Count; i++)
        {
            var e = expected.Layers[i];
            var a = actual.Layers[i];
            Assert.Equal(e.Id, a.Id);
            Assert.Equal(e.Visible, a.Visible);
            Assert.Equal(e.Effect, a.Effect);
            Assert.Equal(e.Blend, a.Blend);
            Assert.Equal(e.Opacity, a.Opacity);
            Assert.Equal(e.Params?.Count ?? 0, a.Params?.Count ?? 0);
            if (e.Params != null && a.Params != null)
                foreach (var pair in e.Params) Assert.Equal(pair.Value, a.Params[pair.Key]);
        }
    }

    private sealed class SwitchableAudio : IAudioSpectrumSource, IAudioCaptureControl
    {
        public int BandCount => 16;
        public bool IsRecording { get; private set; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }

        public void StartRecording()
        {
            StartCalls++;
            IsRecording = true;
        }

        public void StopRecording()
        {
            StopCalls++;
            IsRecording = false;
        }

        public void ReadSpectrum(Span<float> bands) => bands.Clear();
    }

    private sealed class SwitchableScreen : IScreenSampleSource, IScreenCaptureControl, IScreenBackendInfo, IScreenBackendPreference
    {
        public int Columns => 9;
        public int Rows => 4;
        public bool IsSampling { get; private set; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public string ActiveBackend { get; set; } = "DXGI";
        public string Preference { get; private set; } = LightingOptions.ScreenBackendAuto;
        public string Backend => ActiveBackend;

        public void SetBackendPreference(string preference) => Preference = LightingOptions.NormalizeScreenBackendPref(preference);

        public void StartSampling()
        {
            StartCalls++;
            IsSampling = true;
        }

        public void StopSampling()
        {
            StopCalls++;
            IsSampling = false;
        }

        public void Sample(Span<RgbColor> grid) => grid.Clear();
    }
    [Fact]
    public async Task Runtime_StopAsync_HandsBackWhenDeviceIdleSleeping()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var device = new FakeRecoveryLightingDevice();
        var state = StaticLayerState(30, 1);
        state.IdleAction = LightingOptions.IdleActionOff;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = DeviceDocument(state, layout, device),
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = () => true,
        });
        runtime.Start();
        Assert.True(await WaitUntil(() => device.IsIdleSleeping, 4000));
        Assert.False(device.SoftwareStreaming);
        await runtime.StopAsync();
        Assert.True(device.HandBackCalls >= 1);
        Assert.False(device.IsIdleSleeping);
    }

    [Fact]
    public async Task Runtime_StopAsync_WhenHandBackFails_FallsBackToBestEffort()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        keyboard.FailHandBack = true;
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        await runtime.StopAsync();
        Assert.True(keyboard.HandBackCalls >= 1);
        Assert.Equal(1, keyboard.HandBackBestEffortCalls);
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Contains(Snapshot(logs), l => l.Contains("常规交还未通过"));
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("交还固件失败"));
    }

    [Fact]
    public async Task Runtime_SlowHardwareWrite_KeepsRenderCadence()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        keyboard.SubmitDelayMs = 80;
        var layout = TestLayouts.Generic();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(layout, WaveLayerState(30, 0), keyboard, () => true, logs);
        int frames = 0;
        runtime.FrameRendered += (_, _, _) => Interlocked.Increment(ref frames);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > 0, 2000));
        int start = Volatile.Read(ref frames);
        await Task.Delay(1000);
        int count = Volatile.Read(ref frames) - start;
        Assert.InRange(count, 24, 34);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_SlowFrame_ReportsRenderCauseWithRateLimit()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        var layout = TestLayouts.Generic();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(layout, WaveLayerState(30, 0), keyboard, () => true, logs);
        int callbacks = 0;
        runtime.FrameRendered += (_, _, _) =>
        {
            if (Interlocked.Increment(ref callbacks) <= 3) Thread.Sleep(110);
        };
        runtime.Start();
        Assert.True(await WaitUntil(() => Snapshot(logs).Any(l => l.Contains("帧间隔异常")), 4000));
        await Task.Delay(300);
        var slowLogs = Snapshot(logs).Where(l => l.Contains("帧间隔异常")).ToArray();
        Assert.Single(slowLogs);
        Assert.Contains("渲染耗时高", slowLogs[0]);
        Assert.Contains("唤醒迟到=", slowLogs[0]);
        Assert.Contains("上帧耗时=", slowLogs[0]);
        Assert.Contains("取帧延迟=", slowLogs[0]);
        await runtime.StopAsync();
    }
}
