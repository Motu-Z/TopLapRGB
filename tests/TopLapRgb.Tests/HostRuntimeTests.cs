using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;
using Xunit;

namespace TopLapRgb.Tests;

public class HostRuntimeTests
{
    private static FakeLightingDevice CreateDevice() => new();

    private static (FakeLightingDevice Device, FakeFirmwareController Firmware) CreateFirmwareDevice(
        bool canWritePersist = true, string activePreset = "fw-3", params string[] failedPresets)
    {
        var firmware = new FakeFirmwareController
        {
            State = new FirmwareState(true, true, canWritePersist, activePreset,
            [
                new FirmwarePreset("fw-2", "呼吸"),
                new FirmwarePreset("fw-3", "常亮"),
                new FirmwarePreset("fw-51", "自定义画面", true),
            ]),
        };
        foreach (string preset in failedPresets) firmware.FailPresets.Add(preset);
        return (new FakeLightingDevice(firmware), firmware);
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
            Layout = layout,
            State = state,
            Device = device,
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
        Func<bool> demand, List<string> logs, Func<ILightingDevice?, HardwareRecoveryResult?>? recoverer = null)
    {
        return new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = layout,
            State = state,
            Device = device,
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
        List<string> logs, Func<ILightingDevice?, HardwareRecoveryResult?> recoverer, List<TimeSpan> delays)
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
        runtime.FrameRendered += _ => Interlocked.Increment(ref broadcast);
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
    public async Task Runtime_IdleMode_HandsBackInsteadOfWritingBlackCustomFrame()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));

        int savesBefore = keyboard.SaveCalls;
        int handBacksBefore = keyboard.HandBackCalls;
        var next = runtime.GetStateSnapshot();
        next.RunMode = RunMode.Idle;
        runtime.ApplyState(next);

        Assert.False(keyboard.SoftwareStreaming);
        Assert.True(await WaitUntil(() => Snapshot(events).Contains(false), 2000));
        Assert.Equal(handBacksBefore + 1, keyboard.HandBackCalls);
        Assert.Equal(savesBefore, keyboard.SaveCalls);
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("交还固件失败"));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_FirmwareNativeMode_NeverEntersCustomFrame()
    {
        using var marker = new TempMarkerScope();
        var keyboard = CreateDevice();
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var layout = TestLayouts.Generic();
        var state = DefaultState.Create();
        state.RunMode = RunMode.FirmwareNative;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = layout,
            State = state,
            Device = keyboard,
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
            TargetFps = 30,
            Layers =
            [
                new LayerState
                {
                    Id = "l1",
                    Effect = "static",
                    Params = new Dictionary<string, string> { ["color"] = "#ff0000" },
                },
            ],
        };
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = layout,
            State = state,
            Device = keyboard,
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
        runtime.FrameRendered += frame =>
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
        Assert.Equal("static", preserved.Layers[0].Effect);

        runtime.Trigger(0, true);
        Assert.True(await WaitUntil(() =>
        {
            lock (frames) return frames.Count > frameCountIdle && frames[^1].Any(c => c.R > 0);
        }, 2000));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_InputDeviceCountZero_WakesFromIdleSleepAndKeepsRunning()
    {
        var layout = TestLayouts.Generic();
        var state = StaticLayerState(30, 1);
        var device = new FakeRecoveryLightingDevice();
        var input = new FakeInputDeviceStatus();
        var logs = new List<string>();
        var frames = new List<RgbColor[]>();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = layout,
            State = state,
            Device = device,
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
        runtime.FrameRendered += frame =>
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
                Layout = layout,
                State = state,
                Device = device,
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
            Layout = layout,
            State = state,
            Device = device,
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
        var device = new FakeRecoveryLightingDevice();
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = layout,
            State = state,
            Device = device,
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
        Assert.False(keyboard.SoftwareStreaming);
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
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));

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
        Assert.Contains(Snapshot(logs), l => l.Contains("全局热键：restoreSoftware") && l.Contains("ActiveSoftware→ActiveSoftware"));

        var idle = runtime.GetStateSnapshot();
        idle.RunMode = RunMode.Idle;
        runtime.ApplyState(idle);
        Assert.False(keyboard.SoftwareStreaming);
        source.Raise(6, 117);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        AssertLayersEqual(expected, runtime.GetStateSnapshot());
        Assert.Contains(Snapshot(logs), l => l.Contains("restoreSoftware") && l.Contains("Idle→ActiveSoftware"));

        var native = runtime.GetStateSnapshot();
        native.RunMode = RunMode.FirmwareNative;
        runtime.ApplyState(native);
        Assert.False(keyboard.SoftwareStreaming);
        source.Raise(6, 117);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        AssertLayersEqual(expected, runtime.GetStateSnapshot());
        Assert.Contains(Snapshot(logs), l => l.Contains("restoreSoftware") && l.Contains("FirmwareNative→ActiveSoftware"));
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
        Assert.False(keyboard.SoftwareStreaming);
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
        Assert.Contains(Snapshot(logs), l => l.Contains("全局热键：restoreAndNextEffect") && l.Contains("Idle→ActiveSoftware") && l.Contains("灯效 wave→"));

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
        var keyboard = CreateDevice();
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
        Assert.Contains(Snapshot(logs), l => l.Contains("ACPI 热键 190") && l.Contains("restoreSoftware") && l.Contains("ActiveSoftware→ActiveSoftware"));

        var idle = runtime.GetStateSnapshot();
        idle.RunMode = RunMode.Idle;
        runtime.ApplyState(idle);
        Assert.False(keyboard.SoftwareStreaming);
        source.Raise(190);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        AssertLayersEqual(expected, runtime.GetStateSnapshot());
        Assert.Contains(Snapshot(logs), l => l.Contains("restoreSoftware") && l.Contains("Idle→ActiveSoftware"));

        var native = runtime.GetStateSnapshot();
        native.RunMode = RunMode.FirmwareNative;
        runtime.ApplyState(native);
        Assert.False(keyboard.SoftwareStreaming);
        source.Raise(190);
        Assert.Equal(RunMode.ActiveSoftware, runtime.GetStateSnapshot().RunMode);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        AssertLayersEqual(expected, runtime.GetStateSnapshot());
        Assert.Contains(Snapshot(logs), l => l.Contains("restoreSoftware") && l.Contains("FirmwareNative→ActiveSoftware"));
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
        Assert.False(keyboard.SoftwareStreaming);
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
        Assert.Contains(Snapshot(logs), l => l.Contains("ACPI 热键 191") && l.Contains("restoreAndNextEffect") && l.Contains("Idle→ActiveSoftware") && l.Contains("灯效 wave→"));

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
            File.WriteAllText(path, HotkeyConfigJson.SerializeStateDocument("generic", state, hotkeys));
            string raw = File.ReadAllText(path);
            Assert.Contains("\"globalBindings\"", raw);
            Assert.Contains("\"toggleLighting\"", raw);
            Assert.Contains("\"nextEffect\"", raw);
            Assert.Contains("\"restoreSoftware\"", raw);
            Assert.Contains("\"restoreAndNextEffect\"", raw);

            var loaded = HotkeyConfigJson.ReadStateDocument(path);
            Assert.Equal(4, loaded.Hotkeys.GlobalBindings!.Count);
            Assert.Equal((3, 120, HotkeyAction.ToggleLighting), (loaded.Hotkeys.GlobalBindings[0].Modifiers, loaded.Hotkeys.GlobalBindings[0].VirtualKey, loaded.Hotkeys.GlobalBindings[0].Action));
            Assert.Equal((3, 121, HotkeyAction.NextEffect), (loaded.Hotkeys.GlobalBindings[1].Modifiers, loaded.Hotkeys.GlobalBindings[1].VirtualKey, loaded.Hotkeys.GlobalBindings[1].Action));
            Assert.Equal((6, 117, HotkeyAction.RestoreSoftware), (loaded.Hotkeys.GlobalBindings[2].Modifiers, loaded.Hotkeys.GlobalBindings[2].VirtualKey, loaded.Hotkeys.GlobalBindings[2].Action));
            Assert.Equal((6, 118, HotkeyAction.RestoreAndNextEffect), (loaded.Hotkeys.GlobalBindings[3].Modifiers, loaded.Hotkeys.GlobalBindings[3].VirtualKey, loaded.Hotkeys.GlobalBindings[3].Action));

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
            File.WriteAllText(path, HotkeyConfigJson.SerializeStateDocument("generic", DefaultState.Create(), hotkeys));
            string raw = File.ReadAllText(path);
            Assert.Contains("\"restoreSoftware\"", raw);
            Assert.Contains("\"restoreAndNextEffect\"", raw);
            var loaded = HotkeyConfigJson.ReadStateDocument(path);
            Assert.Equal(3, loaded.Hotkeys.Bindings!.Count);
            Assert.Equal(
                [190, 191],
                loaded.Hotkeys.Bindings!.Where(b => b.Code >= 190).Select(b => b.Code).ToArray());
            Assert.Equal(
                [HotkeyAction.RestoreSoftware, HotkeyAction.RestoreAndNextEffect],
                loaded.Hotkeys.Bindings!.Where(b => b.Code >= 190).Select(b => b.Action).ToArray());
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
            File.WriteAllText(path, HotkeyConfigJson.SerializeStateDocument("generic", state, hotkeys));

            var loaded = HotkeyConfigJson.ReadStateDocument(path);
            Assert.Equal(0.5, loaded.State.Brightness, 6);
            Assert.Equal(RunMode.Idle, loaded.State.RunMode);
            Assert.Equal(24, loaded.State.TargetFps);
            Assert.Single(loaded.State.Layers);
            Assert.Equal("wave", loaded.State.Layers[0].Effect);
            Assert.False(loaded.Hotkeys.Enabled);
            Assert.Equal(10, loaded.Hotkeys.BrightnessStepPercent);
            Assert.Equal(200, loaded.Hotkeys.Bindings![0].Code);

            var logs = new List<string>();
            var missing = HotkeyConfigJson.ReadStateDocument(Path.Combine(dir, "missing.json"), logs.Add);
            Assert.Equal(1, missing.State.Brightness);
            Assert.Equal(RunMode.ActiveSoftware, missing.State.RunMode);
            Assert.Single(missing.State.Layers);
            Assert.Empty(missing.Hotkeys.Bindings!);
            Assert.NotEmpty(logs);

            string bad = Path.Combine(dir, "bad.json");
            File.WriteAllText(bad, "{not json");
            logs.Clear();
            var fromBad = HotkeyConfigJson.ReadStateDocument(bad, logs.Add);
            Assert.Single(fromBad.State.Layers);
            Assert.Equal(25, fromBad.Hotkeys.BrightnessStepPercent);
            Assert.NotEmpty(logs);

            string noState = Path.Combine(dir, "nostate.json");
            File.WriteAllText(noState, "{\"layoutId\":\"generic\",\"hotkeys\":{\"enabled\":false,\"brightnessStepPercent\":50,\"bindings\":[{\"code\":300,\"action\":\"brightnessDown\"}]}}");
            logs.Clear();
            var fromNoState = HotkeyConfigJson.ReadStateDocument(noState, logs.Add);
            Assert.Equal("wave", fromNoState.State.Layers[0].Effect);
            Assert.False(fromNoState.Hotkeys.Enabled);
            Assert.Equal(50, fromNoState.Hotkeys.BrightnessStepPercent);
            Assert.Equal(300, fromNoState.Hotkeys.Bindings![0].Code);
            Assert.NotEmpty(logs);

            string badState = Path.Combine(dir, "badstate.json");
            File.WriteAllText(badState, "{\"state\":{\"brightness\":\"oops\"}}");
            logs.Clear();
            var fromBadState = HotkeyConfigJson.ReadStateDocument(badState, logs.Add);
            Assert.Equal(1, fromBadState.State.Brightness);
            Assert.Single(fromBadState.State.Layers);
            Assert.Empty(fromBadState.Hotkeys.Bindings!);
            Assert.NotEmpty(logs);

            string stateOnly = Path.Combine(dir, "stateonly.json");
            File.WriteAllText(stateOnly, "{\"state\":{\"brightness\":0.75,\"runMode\":\"Idle\"}}");
            logs.Clear();
            var fromStateOnly = HotkeyConfigJson.ReadStateDocument(stateOnly, logs.Add);
            Assert.Equal(0.75, fromStateOnly.State.Brightness, 6);
            Assert.Equal(RunMode.Idle, fromStateOnly.State.RunMode);
            Assert.Equal(25, fromStateOnly.Hotkeys.BrightnessStepPercent);
            Assert.NotEmpty(logs);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void StateDocumentV2_MigratesV1LayoutAndClaimsPreferredDeviceKey()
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

            var loaded = HotkeyConfigJson.ReadStateDocument(path, preferredDeviceKey: "hid:048D:6006:FF03:1");
            Assert.Equal(RunMode.Idle, loaded.State.RunMode);
            Assert.Equal(0.65, loaded.State.Brightness, 6);
            Assert.Equal(30, loaded.State.TargetFps);
            Assert.Equal(1.2, loaded.State.GlobalSpeedScale, 6);
            Assert.Single(loaded.State.Layers);
            Assert.Equal("static", loaded.State.Layers[0].Effect);
            Assert.False(loaded.Hotkeys.Enabled);
            Assert.Equal(50, loaded.Hotkeys.BrightnessStepPercent);
            Assert.Equal(HotkeyAction.BrightnessUp, loaded.Hotkeys.Bindings![0].Action);

            string migrated = HotkeyConfigJson.SerializeStateDocument("tongfang-gm5-ansi-85", loaded.State, loaded.Hotkeys, "hid:048D:6006:FF03:1");
            using var doc = JsonDocument.Parse(migrated);
            var root = doc.RootElement;
            Assert.Equal(2, root.GetProperty("version").GetInt32());
            Assert.Equal("Idle", root.GetProperty("global").GetProperty("runMode").GetString());
            Assert.Equal(0.65, root.GetProperty("global").GetProperty("brightness").GetDouble());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("global").GetProperty("screen").GetProperty("displayId").ValueKind);
            var device = root.GetProperty("devices").GetProperty("hid:048D:6006:FF03:1");
            Assert.Equal("tongfang-gm5-ansi-85", device.GetProperty("layoutId").GetString());
            Assert.Equal("static", device.GetProperty("layers")[0].GetProperty("effect").GetString());
            Assert.Equal("independent", device.GetProperty("syncMode").GetString());
            Assert.Equal(1, device.GetProperty("coordRect").GetProperty("w").GetDouble());
            Assert.Equal(50, root.GetProperty("global").GetProperty("hotkeys").GetProperty("brightnessStepPercent").GetInt32());

            string keyed = Path.Combine(dir, "keyed.json");
            File.WriteAllText(keyed, migrated);
            var byKey = HotkeyConfigJson.ReadStateDocument(keyed, preferredDeviceKey: "hid:048D:6006:FF03:1");
            Assert.Equal(RunMode.Idle, byKey.State.RunMode);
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
            File.WriteAllText(bad, "{\"version\":2,\"global\":{\"brightness\":\"oops\"},\"devices\":{\"default\":{\"layers\":\"oops\"}}}");
            var logs = new List<string>();
            var fallback = HotkeyConfigJson.ReadStateDocument(bad, logs.Add);
            Assert.Equal(1, fallback.State.Brightness);
            Assert.Equal("wave", fallback.State.Layers[0].Effect);
            Assert.Empty(fallback.Hotkeys.Bindings!);
            Assert.NotEmpty(logs);

            string path = Path.Combine(dir, "keep.json");
            var state = DefaultState.Create();
            state.Brightness = 0.3;
            var initial = new HotkeyConfig { Enabled = true, BrightnessStepPercent = 10, Bindings = [] };
            HotkeyConfigJson.WriteStateFile(path, "generic", state, initial, "hid:048D:6006:FF03:1");
            string before = File.ReadAllText(path);
            using (var doc = JsonDocument.Parse(before))
                Assert.True(doc.RootElement.GetProperty("devices").TryGetProperty("hid:048D:6006:FF03:1", out _));

            var updated = new HotkeyConfig
            {
                Enabled = false,
                BrightnessStepPercent = 40,
                Bindings = [new HotkeyBinding { Code = 300, Action = HotkeyAction.BrightnessUp }],
            };
            HotkeyConfigJson.WriteHotkeysToStateFile(path, updated);
            Assert.False(File.Exists(path + ".tmp"));
            var reloaded = HotkeyConfigJson.ReadStateDocument(path, preferredDeviceKey: "hid:048D:6006:FF03:1");
            Assert.Equal(0.3, reloaded.State.Brightness, 6);
            Assert.False(reloaded.Hotkeys.Enabled);
            Assert.Equal(40, reloaded.Hotkeys.BrightnessStepPercent);
            Assert.Equal(300, reloaded.Hotkeys.Bindings![0].Code);
            using (var doc = JsonDocument.Parse(File.ReadAllText(path)))
                Assert.True(doc.RootElement.GetProperty("devices").TryGetProperty("hid:048D:6006:FF03:1", out _));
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
        var state1 = DefaultState.Create();
        state1.Brightness = 0.5;
        string first = HotkeyConfigJson.SerializeStateDocument("tongfang-ansi-101", state1, hotkeys);

        var state2 = DefaultState.Create();
        state2.Brightness = 0.9;
        string second = HotkeyConfigJson.SerializeStateDocument("tongfang-ansi-101", state2, hotkeys);

        using var doc1 = JsonDocument.Parse(first);
        using var doc2 = JsonDocument.Parse(second);
        Assert.Equal(2, doc1.RootElement.GetProperty("version").GetInt32());
        var global1 = doc1.RootElement.GetProperty("global");
        var global2 = doc2.RootElement.GetProperty("global");
        Assert.Equal(0.5, global1.GetProperty("brightness").GetDouble());
        Assert.Equal(0.9, global2.GetProperty("brightness").GetDouble());
        Assert.Equal("ActiveSoftware", global2.GetProperty("runMode").GetString());
        Assert.Equal(global1.GetProperty("hotkeys").GetRawText(), global2.GetProperty("hotkeys").GetRawText());
        var device2 = doc2.RootElement.GetProperty("devices").GetProperty("default");
        Assert.Equal("tongfang-ansi-101", device2.GetProperty("layoutId").GetString());
        Assert.Equal("independent", device2.GetProperty("syncMode").GetString());
        Assert.Equal(0.9, device2.GetProperty("brightness").GetDouble());
        Assert.Single(device2.GetProperty("layers").EnumerateArray());

        var node = global2.GetProperty("hotkeys");
        Assert.Equal(10, node.GetProperty("brightnessStepPercent").GetInt32());
        Assert.Equal(200, node.GetProperty("bindings")[0].GetProperty("code").GetInt32());
        Assert.Equal("brightnessDown", node.GetProperty("bindings")[0].GetProperty("action").GetString());

        var readBack = HotkeyConfigJson.ReadHotkeysFromElement(doc2.RootElement);
        Assert.Equal(10, readBack.BrightnessStepPercent);
        Assert.Equal(201, readBack.Bindings![1].Code);
        Assert.Equal(HotkeyAction.BrightnessUp, readBack.Bindings[1].Action);
    }

    [Fact]
    public async Task Runtime_ApplyState_PreservesReadOnlyFieldsAndClampsDcSettings()
    {
        var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = TestLayouts.Generic(),
            State = new LightingState { PowerEnv = PowerEnv.DC, HwCap = HwCapability.FourZone, LastUsedPort = 23456 },
        });
        await using (runtime)
        {
            runtime.ApplyState(new LightingState
            {
                PowerEnv = PowerEnv.AC,
                HwCap = HwCapability.OneZone,
                DcMaxFps = 999,
                DcBrightnessCap = 2,
                DcSpeedScale = 5,
                PreferredPort = 8080,
                OpenInAppWindow = false,
            });
            var snapshot = runtime.GetStateSnapshot();
            Assert.Equal(PowerEnv.DC, snapshot.PowerEnv);
            Assert.Equal(HwCapability.FourZone, snapshot.HwCap);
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
                DcMaxFps = 0,
                DcBrightnessCap = -1,
                DcSpeedScale = 0.01,
                PreferredPort = 80,
            });
            snapshot = runtime.GetStateSnapshot();
            Assert.Equal(PowerEnv.DC, snapshot.PowerEnv);
            Assert.Equal(HwCapability.FourZone, snapshot.HwCap);
            Assert.Equal(15, snapshot.DcMaxFps);
            Assert.Equal(0, snapshot.DcBrightnessCap);
            Assert.Equal(0.1, snapshot.DcSpeedScale);
            Assert.Equal(0, snapshot.PreferredPort);
        }
    }

    [Fact]
    public async Task Server_PostState_RejectsOversizedBody()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        using var http = new HttpClient();
        string url = server.Url + "/api/state";

        using var okReq = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent("{\"brightness\":0.5}", System.Text.Encoding.UTF8, "application/json"),
        };
        okReq.Headers.Add("X-Token", "test-token");
        using var okResp = await http.SendAsync(okReq);
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        Assert.Equal(0.5, server.Runtime.GetStateSnapshot().Brightness, 6);

        using var bigReq = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(new string(' ', 256 * 1024 + 1), System.Text.Encoding.UTF8, "application/json"),
        };
        bigReq.Headers.Add("X-Token", "test-token");
        using var bigResp = await http.SendAsync(bigReq);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, bigResp.StatusCode);
        Assert.Equal(0.5, server.Runtime.GetStateSnapshot().Brightness, 6);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_OriginCheck_AllowsLoopbackAndLocalhost_RejectsOtherOrigins()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
        });
        await server.StartAsync();
        int port = new Uri(server.Url).Port;
        using var http = new HttpClient();
        string url = server.Url + "/api/state";

        async Task<HttpStatusCode> PostAsync(string? token, string? origin)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent("{\"brightness\":0.5}", System.Text.Encoding.UTF8, "application/json"),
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
    public async Task Server_GetIndex_InjectsTokenWithNoStore()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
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
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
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
        Assert.Equal(6, LightingJson.Options.Converters.Count);
        Assert.Equal(JsonNamingPolicy.CamelCase, LightingJson.Options.PropertyNamingPolicy);
        Assert.True(LightingJson.Options.PropertyNameCaseInsensitive);
        var state = new LightingState { RunMode = RunMode.Idle, DcPolicy = DcPolicy.PowerSave };
        string json = JsonSerializer.Serialize(state, LightingJson.Options);
        Assert.Contains("\"runMode\":\"Idle\"", json);
        Assert.Contains("\"dcPolicy\":\"PowerSave\"", json);
        var hotkeys = new HotkeyConfig { Bindings = [new HotkeyBinding { Code = 200, Action = HotkeyAction.BrightnessDown }] };
        string doc = HotkeyConfigJson.SerializeStateDocument("generic", state, hotkeys);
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
        runtime.FrameRendered += _ => Interlocked.Increment(ref frames);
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
        runtime.FrameRendered += _ => Interlocked.Increment(ref frames);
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
        int frames = 0;
        runtime.FrameRendered += _ => Interlocked.Increment(ref frames);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > 0, 2000));
        await Task.Delay(1300);

        int idleBaseline = Volatile.Read(ref frames);
        await Task.Delay(1000);
        int idleDelta = Volatile.Read(ref frames) - idleBaseline;
        Assert.InRange(idleDelta, 0, 8);

        runtime.NotifyUserActivity();
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) > idleBaseline, 1000));
        int resumeBaseline = Volatile.Read(ref frames);
        await Task.Delay(1000);
        int resumed = Volatile.Read(ref frames) - resumeBaseline;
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
        runtime.FrameRendered += _ => Interlocked.Increment(ref frames);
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
        HardwareRecoveryResult? Recover(ILightingDevice? failed)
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
        HardwareRecoveryResult? Recover(ILightingDevice? failed)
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
        HardwareRecoveryResult? Recover(ILightingDevice? failed)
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
        HardwareRecoveryResult? Recover(ILightingDevice? failed)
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
        HardwareRecoveryResult? Recover(ILightingDevice? failed)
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
        HardwareRecoveryResult? Recover(ILightingDevice? failed)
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
            Layout = layout,
            State = DefaultState.Create(),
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
            Layout = layout,
            State = DefaultState.Create(),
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
        HardwareRecoveryResult? Recover(ILightingDevice? failed)
        {
            Interlocked.Increment(ref recoverCalls);
            recoveredKeyboard = CreateDevice();
            return new HardwareRecoveryResult(recoveredKeyboard);
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        runtime.Start();
        Assert.True(await WaitUntil(() => oldKeyboard.SoftwareStreaming, 2000));
        runtime.SuspendOutput();
        Assert.False(oldKeyboard.SoftwareStreaming);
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
            Layout = layout,
            State = state,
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
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = layout,
            State = state,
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
            Layout = layout,
            State = state,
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
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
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
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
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
            Assert.Contains("\"state\"", body);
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
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = null,
            LeaseWarning = "device busy",
        });
        await server.StartAsync();
        using var http = new HttpClient();
        using var resp = await http.GetAsync(server.Url + "/api/state");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("layout", out _));
        Assert.True(root.TryGetProperty("effects", out _));
        Assert.True(root.TryGetProperty("firmware", out _));
        Assert.True(root.TryGetProperty("state", out _));
        Assert.False(root.GetProperty("hardwareAttached").GetBoolean());
        Assert.False(root.GetProperty("hardwareFaulted").GetBoolean());
        Assert.Equal("device busy", root.GetProperty("leaseWarning").GetString());
        var caps = root.GetProperty("capabilities");
        Assert.True(caps.GetProperty("audioAvailable").GetBoolean());
        Assert.True(caps.GetProperty("screenAvailable").GetBoolean());
        Assert.False(caps.GetProperty("telemetryAvailable").GetBoolean());
        Assert.False(caps.GetProperty("firmwareRead").GetBoolean());
        Assert.False(caps.GetProperty("firmwarePersist").GetBoolean());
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
            Layout = layout,
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Device = keyboard,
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
            Assert.True(root.GetProperty("hardwareAttached").GetBoolean());
            Assert.False(root.GetProperty("hardwareFaulted").GetBoolean());
            Assert.Equal("fw-2", root.GetProperty("firmware").GetProperty("activePreset").GetString());
            var caps = root.GetProperty("capabilities");
            Assert.True(caps.GetProperty("firmwareRead").GetBoolean());
            Assert.True(caps.GetProperty("firmwarePersist").GetBoolean());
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
            Assert.Equal("FirmwareNative", doc.RootElement.GetProperty("state").GetProperty("runMode").GetString());
            Assert.Equal("fw-2", doc.RootElement.GetProperty("firmware").GetProperty("activePreset").GetString());
        }
        int outputsAfterSwitch = keyboard.SubmitCalls;
        await Task.Delay(300);
        Assert.Equal(outputsAfterSwitch, keyboard.SubmitCalls);
        Assert.False(keyboard.SoftwareStreaming);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwarePreset_SwitchFailure_RollsBackToSoftwareMode()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var (keyboard, firmware) = CreateFirmwareDevice(failedPresets: "fw-51");
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = layout,
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Device = keyboard,
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.Equal("fw-3", firmware.State.ActivePreset);

        using var http = new HttpClient();
        using (var req = new HttpRequestMessage(HttpMethod.Post, server.Url + "/api/firmware/preset")
        {
            Content = new StringContent("{\"presetId\":\"fw-51\",\"persist\":false}", Encoding.UTF8, "application/json"),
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
            Assert.Equal("ActiveSoftware", doc.RootElement.GetProperty("state").GetProperty("runMode").GetString());
            Assert.Equal("fw-3", doc.RootElement.GetProperty("firmware").GetProperty("activePreset").GetString());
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
            Layout = layout,
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Device = keyboard,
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
            Assert.Equal("FirmwareNative", root.GetProperty("state").GetProperty("runMode").GetString());
            Assert.Equal("fw-51", root.GetProperty("firmware").GetProperty("activePreset").GetString());
        }
        int outputsAfterSave = keyboard.SubmitCalls;
        await Task.Delay(300);
        Assert.Equal(outputsAfterSave, keyboard.SubmitCalls);
        Assert.False(keyboard.SoftwareStreaming);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwareSave_ValidatesCapabilitiesAndPersist()
    {
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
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
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Device = device,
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
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
            Device = device,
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
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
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
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Device = device,
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => device.SoftwareStreaming && device.SubmitCalls > 0, 2000));
        using var http = new HttpClient();
        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.True(root.GetProperty("hardwareAttached").GetBoolean());
            Assert.False(root.GetProperty("hardwareFaulted").GetBoolean());
            var caps = root.GetProperty("capabilities");
            Assert.False(caps.GetProperty("firmwareRead").GetBoolean());
            Assert.False(caps.GetProperty("firmwarePersist").GetBoolean());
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
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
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
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = layout,
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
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
        Assert.Equal(1 + layout.Leds.Length * 3, frame.Length);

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
            Layout = layout,
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Device = keyboard,
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        using var ws = new ClientWebSocket();
        string wsUrl = server.Url.Replace("http://", "ws://", StringComparison.Ordinal) + "/ws?token=test-token";
        await ws.ConnectAsync(new Uri(wsUrl), CancellationToken.None);
        byte[] frame = await ReceiveUntilAsync(ws, m => m.Length > 0 && m[0] == 0x01, 3000);
        Assert.Equal(1 + layout.Leds.Length * 3, frame.Length);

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
        var persisted = new List<LightingState>();
        var firstEntered = new ManualResetEventSlim(false);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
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
            Assert.Equal(0.8, persisted[^1].Brightness, 6);
        }
    }

    [Fact]
    public void HotkeyConfigJson_WriteToStateFile_PreservesExistingFieldsAndRoundTrips()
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
                Assert.Equal(0.4, root.GetProperty("global").GetProperty("brightness").GetDouble());
                Assert.Equal(10, root.GetProperty("global").GetProperty("hotkeys").GetProperty("brightnessStepPercent").GetInt32());
                Assert.Equal("generic", root.GetProperty("devices").GetProperty("default").GetProperty("layoutId").GetString());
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
            Layout = TestLayouts.Generic(),
            State = state,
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
            Layout = TestLayouts.Generic(),
            State = state,
            ServeEmbeddedUi = false,
        }))
        {
            await first.StartAsync();
            firstPort = first.Port;
            Assert.Equal(firstPort, state.LastUsedPort);
        }

        await using var second = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = TestLayouts.Generic(),
            State = state,
            PreferredPort = 0,
            ServeEmbeddedUi = false,
        });
        await second.StartAsync();
        Assert.Equal(firstPort, second.Port);
        Assert.False(second.PortFallback);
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

    private sealed class SwitchableScreen : IScreenSampleSource, IScreenCaptureControl
    {
        public int Columns => 9;
        public int Rows => 4;
        public bool IsSampling { get; private set; }
        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }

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
}
