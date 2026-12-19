using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Drivers.Tongfang.Hid;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;
using Xunit;

namespace TopLapRgb.Tests;

public class HostRuntimeTests
{
    private static readonly byte[] NativeReadback = [0, 0x88, 2, 3, 5, 25, 8, 2, 0];

    private static (FakeHidChannel Channel, TongfangProbeResult Probe, TongfangKeyboard Keyboard) CreateKeyboard()
    {
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        for (int i = 0; i < 500; i++) channel.FeatureResponses.Enqueue(NativeReadback.ToArray());
        var probe = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        Assert.NotNull(probe.Keyboard);
        return (channel, probe, probe.Keyboard!);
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

    private static TopLapRgbRuntime CreateRuntime(TongfangKeyboard keyboard, Func<bool> demand, List<bool> events, List<string> logs,
        IAcpiKeyEventSource? acpiKeys = null, HotkeyConfig? hotkeys = null)
    {
        var layout = TestLayouts.Generic();
        var state = DefaultState.Create();
        state.RunMode = RunMode.ActiveSoftware;
        var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = layout,
            State = state,
            Keyboard = keyboard,
            Pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard),
            Audio = new StubAudio(),
            Screen = new StubScreen(),
            Telemetry = new StubTelemetry(),
            FrameDemand = demand,
            AcpiKeyEvents = acpiKeys,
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

    private sealed class SlowWriteHidChannel : IHidChannel
    {
        private readonly FakeHidChannel _inner;
        private readonly int _writeDelayMs;
        private readonly ManualResetEventSlim _writeEntered = new(false);

        public SlowWriteHidChannel(FakeHidChannel inner, int writeDelayMs)
        {
            _inner = inner;
            _writeDelayMs = writeDelayMs;
        }

        public ManualResetEventSlim WriteEntered => _writeEntered;
        public HidDeviceDescriptor Descriptor => _inner.Descriptor;
        public bool IsOpen => _inner.IsOpen;
        public int LastError => _inner.LastError;
        public bool Open() => _inner.Open();
        public bool SetFeature(byte[] report) => _inner.SetFeature(report);
        public bool GetFeature(byte[] report) => _inner.GetFeature(report);

        public bool Write(byte[] report)
        {
            _writeEntered.Set();
            Thread.Sleep(_writeDelayMs);
            return _inner.Write(report);
        }

        public void Dispose() => _inner.Dispose();
    }

    private static TopLapRgbRuntime CreateRuntime(KeyboardLayout layout, LightingState state, TongfangKeyboard keyboard,
        Func<bool> demand, List<string> logs, Func<TongfangKeyboard?, HardwareRecoveryResult?>? recoverer = null)
    {
        return new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = layout,
            State = state,
            Keyboard = keyboard,
            Pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard),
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

    private static (FakeHidChannel Channel, TongfangProbeResult Probe, TongfangKeyboard Keyboard) CreateFreshKeyboard()
    {
        var channel = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        for (int i = 0; i < 500; i++) channel.FeatureResponses.Enqueue(NativeReadback.ToArray());
        var probe = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        Assert.NotNull(probe.Keyboard);
        return (channel, probe, probe.Keyboard!);
    }

    private static TopLapRgbRuntime CreateRecoverableRuntime(KeyboardLayout layout, LightingState state, TongfangKeyboard keyboard,
        List<string> logs, Func<TongfangKeyboard?, HardwareRecoveryResult?> recoverer, List<TimeSpan> delays)
    {
        var runtime = CreateRuntime(layout, state, keyboard, () => true, logs, recoverer);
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        int demand = 0;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        int broadcast = 0;
        runtime.FrameRendered += _ => Interlocked.Increment(ref broadcast);
        runtime.Start();

        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.Contains(true, Snapshot(events));
        Assert.True(await WaitUntil(() => channel.SnapshotOutputWrites().Length > 0, 2000));
        Assert.Contains(channel.SnapshotFeatureWrites(), w => w.Length >= 4 && w[1] == 8 && w[3] == 51);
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));

        int mark = channel.SnapshotFeatureWrites().Length;
        var next = runtime.GetStateSnapshot();
        next.RunMode = RunMode.Idle;
        runtime.ApplyState(next);

        Assert.False(keyboard.SoftwareStreaming);
        Assert.True(await WaitUntil(() => Snapshot(events).Contains(false), 2000));
        Assert.DoesNotContain(channel.SnapshotFeatureWrites().Skip(mark), w => w.Length >= 4 && w[1] == 8 && w[3] == 51);
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("交还固件失败"));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_FirmwareNativeMode_NeverEntersCustomFrame()
    {
        using var marker = new TempMarkerScope();
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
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
            Keyboard = keyboard,
            Pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard),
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
        Assert.DoesNotContain(channel.SnapshotFeatureWrites(), w => w.Length >= 4 && w[1] == 8 && w[3] == 51);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_ReportsFrameBudgetOnStop()
    {
        using var marker = new TempMarkerScope();
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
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
            Keyboard = keyboard,
            Pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard),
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
        int outputCountIdle = channel.SnapshotOutputWrites().Length;
        await Task.Delay(400);
        lock (frames) Assert.Equal(frameCountIdle, frames.Count);
        Assert.Equal(outputCountIdle, channel.SnapshotOutputWrites().Length);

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
    public async Task Runtime_AcpiKeyCode_AdjustsBrightnessAndReentersSoftwareStream()
    {
        using var marker = new TempMarkerScope();
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeAcpiKeyEventSource();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs, source, HotkeyConfig.CreateDefault());
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        await Task.Delay(150);

        int mark = channel.SnapshotFeatureWrites().Length;
        source.Raise(177);
        Assert.Equal(0.75, runtime.GetStateSnapshot().Brightness, 6);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Contains(channel.SnapshotFeatureWrites().Skip(mark), w => w.Length >= 4 && w[1] == 0x12 && w[3] == 3);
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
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

        int mark = channel.SnapshotFeatureWrites().Length;
        source.Raise(200);
        Assert.Equal(0.9, runtime.GetStateSnapshot().Brightness, 6);
        Assert.True(keyboard.SoftwareStreaming);
        Assert.Contains(channel.SnapshotFeatureWrites().Skip(mark), w => w.Length >= 4 && w[1] == 0x12 && w[3] == 3);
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeAcpiKeyEventSource();
        await using var runtime = CreateRuntime(keyboard, () => false, events, logs, source, HotkeyConfig.CreateDefault());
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => false, events, logs, null, HotkeyConfig.CreateDefault());
        runtime.Start();
        var owned = runtime.OwnedKeySource;
        Assert.NotNull(owned);
        Assert.False(owned!.Disposed);
        await runtime.StopAsync();
        Assert.True(owned.Disposed);
        Assert.Null(runtime.OwnedKeySource);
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
            int[] defaultCodes = [177, 178];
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
            Assert.Equal([177, 178], missing.Hotkeys.Bindings!.Select(b => b.Code).ToArray());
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
            Assert.Equal([177, 178], fromBadState.Hotkeys.Bindings!.Select(b => b.Code).ToArray());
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
        Assert.Equal(0.5, doc1.RootElement.GetProperty("state").GetProperty("brightness").GetDouble());
        Assert.Equal(0.9, doc2.RootElement.GetProperty("state").GetProperty("brightness").GetDouble());
        Assert.Equal("ActiveSoftware", doc2.RootElement.GetProperty("state").GetProperty("runMode").GetString());
        Assert.Equal(doc1.RootElement.GetProperty("hotkeys").GetRawText(), doc2.RootElement.GetProperty("hotkeys").GetRawText());

        var node = doc2.RootElement.GetProperty("hotkeys");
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
            State = new LightingState { PowerEnv = PowerEnv.DC, HwCap = HwCapability.FourZone },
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
            });
            var snapshot = runtime.GetStateSnapshot();
            Assert.Equal(PowerEnv.DC, snapshot.PowerEnv);
            Assert.Equal(HwCapability.FourZone, snapshot.HwCap);
            Assert.Equal(120, snapshot.DcMaxFps);
            Assert.Equal(1, snapshot.DcBrightnessCap);
            Assert.Equal(2.0, snapshot.DcSpeedScale);

            runtime.ApplyState(new LightingState
            {
                PowerEnv = PowerEnv.AC,
                HwCap = HwCapability.OneZone,
                DcMaxFps = 0,
                DcBrightnessCap = -1,
                DcSpeedScale = 0.01,
            });
            snapshot = runtime.GetStateSnapshot();
            Assert.Equal(PowerEnv.DC, snapshot.PowerEnv);
            Assert.Equal(HwCapability.FourZone, snapshot.HwCap);
            Assert.Equal(15, snapshot.DcMaxFps);
            Assert.Equal(0, snapshot.DcBrightnessCap);
            Assert.Equal(0.1, snapshot.DcSpeedScale);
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
        Assert.Equal(5, LightingJson.Options.Converters.Count);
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));

        channel.FailWrites = true;
        Assert.True(await WaitUntil(() => keyboard.Faulted, 2000));
        Assert.True(await WaitUntil(() => Snapshot(events).Contains(false), 2000));
        Assert.Contains(Snapshot(logs), l => l.Contains("硬件帧写入失败"));

        await Task.Delay(100);
        int features = channel.SnapshotFeatureWrites().Length;
        int outputs = channel.OutputWrites.Count;
        await Task.Delay(300);
        Assert.Equal(features, channel.SnapshotFeatureWrites().Length);
        Assert.Equal(outputs, channel.OutputWrites.Count);
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("交还固件失败"));
        Assert.DoesNotContain(Snapshot(logs), l => l.Contains("自动恢复"));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_SlowHardwareWrite_DoesNotBlockStateAccess()
    {
        using var marker = new TempMarkerScope();
        var inner = TongfangTestData.Channel(firmware: 0x22, effect: 3);
        for (int i = 0; i < 500; i++) inner.FeatureResponses.Enqueue(NativeReadback.ToArray());
        var channel = new SlowWriteHidChannel(inner, 30);
        var probe = TongfangProbe.Probe(TongfangTestData.Channels(), null, null, _ => channel);
        Assert.NotNull(probe.Keyboard);
        using var probeScope = probe;
        var keyboard = probe.Keyboard!;
        int demand = 1;
        var events = new List<bool>();
        var logs = new List<string>();
        await using var runtime = CreateRuntime(keyboard, () => Volatile.Read(ref demand) == 1, events, logs);
        runtime.Start();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.True(channel.WriteEntered.Wait(2000));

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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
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
        int outputWrites = channel.SnapshotOutputWrites().Length;
        await Task.Delay(300);
        Assert.Equal(1, Volatile.Read(ref frames));
        Assert.Equal(outputWrites, channel.SnapshotOutputWrites().Length);

        var same = runtime.GetStateSnapshot();
        runtime.ApplyState(same);
        Assert.True(await WaitUntil(() => Volatile.Read(ref frames) >= 2, 2000));
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_ConcurrentStateAndHardwareCalls_DoNotDeadlock()
    {
        using var marker = new TempMarkerScope();
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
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
        var (oldChannel, oldProbe, oldKeyboard) = CreateKeyboard();
        using var oldProbeScope = oldProbe;
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        TongfangKeyboard? failedArg = null;
        FakeHidChannel? recoveredChannel = null;
        TongfangKeyboard? recoveredKeyboard = null;
        TongfangProbeResult? recoveredProbe = null;
        HardwareRecoveryResult? Recover(TongfangKeyboard? failed)
        {
            Interlocked.Increment(ref recoverCalls);
            failedArg = failed;
            var (channel, probe, keyboard) = CreateFreshKeyboard();
            recoveredChannel = channel;
            recoveredKeyboard = keyboard;
            recoveredProbe = probe;
            return new HardwareRecoveryResult(keyboard, new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard));
        }

        var events = new List<bool>();
        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        runtime.SoftwareOutputChanged += active =>
        {
            lock (events) events.Add(active);
        };
        try
        {
            runtime.Start();
            Assert.True(await WaitUntil(() => oldKeyboard.SoftwareStreaming, 2000));
            oldChannel.FailWrites = true;

            Assert.True(await WaitUntil(() => Snapshot(events).Contains(false), 2000));
            Assert.True(await WaitUntil(() => Volatile.Read(ref recoverCalls) > 0
                && recoveredKeyboard is { } recovered && recovered.SoftwareStreaming
                && recoveredChannel != null && recoveredChannel.SnapshotOutputWrites().Length > 0, 3000));

            Assert.Equal(1, Volatile.Read(ref recoverCalls));
            Assert.Same(oldKeyboard, failedArg);
            Assert.NotSame(oldKeyboard, recoveredKeyboard);
            Assert.False(oldChannel.IsOpen);
            var delaySnapshot = delays.ToArray();
            Assert.Equal(TimeSpan.FromSeconds(2), delaySnapshot[0]);
            bool[] eventSnapshot = Snapshot(events);
            Assert.Contains(true, eventSnapshot);
            Assert.Contains(false, eventSnapshot);
            Assert.True(eventSnapshot.Length >= 3 && eventSnapshot[0] && !eventSnapshot[1] && eventSnapshot[2]);
            Assert.Contains(Snapshot(logs), l => l.Contains("硬件已恢复"));
            await runtime.StopAsync();
        }
        finally
        {
            recoveredProbe?.Dispose();
        }
    }

    [Fact]
    public async Task Runtime_AbandonedChannel_RecoversWithFreshInstanceWithoutTouchingOldChannel()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var (oldChannel, oldProbe, oldKeyboard) = CreateKeyboard();
        using var oldProbeScope = oldProbe;
        oldChannel.IsAbandoned = true;
        int openBefore = oldChannel.OpenCalls;
        int featureBefore = oldChannel.FeatureCalls;
        int writeBefore = oldChannel.WriteCalls;
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        TongfangKeyboard? failedArg = null;
        TongfangKeyboard? recoveredKeyboard = null;
        TongfangProbeResult? recoveredProbe = null;
        HardwareRecoveryResult? Recover(TongfangKeyboard? failed)
        {
            failedArg = failed;
            var (channel, probe, keyboard) = CreateFreshKeyboard();
            _ = channel;
            recoveredKeyboard = keyboard;
            recoveredProbe = probe;
            return new HardwareRecoveryResult(keyboard, new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard));
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        try
        {
            Assert.True(oldKeyboard.IsChannelAbandoned);
            runtime.Start();
            Assert.True(await WaitUntil(() => recoveredKeyboard is { SoftwareStreaming: true }, 3000));

            Assert.Same(oldKeyboard, failedArg);
            Assert.NotSame(oldKeyboard, recoveredKeyboard);
            Assert.Equal(openBefore, oldChannel.OpenCalls);
            Assert.Equal(featureBefore, oldChannel.FeatureCalls);
            Assert.Equal(writeBefore, oldChannel.WriteCalls);
            Assert.False(oldChannel.IsOpen);
            await runtime.StopAsync();
        }
        finally
        {
            recoveredProbe?.Dispose();
        }
    }

    [Fact]
    public async Task Runtime_RecoveryExhausted_StopsRetryingWithoutLogSpam()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var state = WaveLayerState(15, 0);
        var (oldChannel, oldProbe, oldKeyboard) = CreateKeyboard();
        using var oldProbeScope = oldProbe;
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        HardwareRecoveryResult? Recover(TongfangKeyboard? failed)
        {
            Interlocked.Increment(ref recoverCalls);
            return null;
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        runtime.Start();
        Assert.True(await WaitUntil(() => oldKeyboard.SoftwareStreaming, 2000));
        oldChannel.FailWrites = true;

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
        var (oldChannel, oldProbe, oldKeyboard) = CreateKeyboard();
        using var oldProbeScope = oldProbe;
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        HardwareRecoveryResult? Recover(TongfangKeyboard? failed)
        {
            Interlocked.Increment(ref recoverCalls);
            return null;
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        runtime.Start();
        Assert.True(await WaitUntil(() => oldKeyboard.SoftwareStreaming, 2000));
        oldChannel.FailWrites = true;
        var pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, oldKeyboard);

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
                    runtime.AttachHardware(oldKeyboard, pipeline);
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
        var (oldChannel, oldProbe, oldKeyboard) = CreateKeyboard();
        using var oldProbeScope = oldProbe;
        _ = oldChannel;
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        TongfangKeyboard? recoveredKeyboard = null;
        TongfangProbeResult? recoveredProbe = null;
        HardwareRecoveryResult? Recover(TongfangKeyboard? failed)
        {
            Interlocked.Increment(ref recoverCalls);
            var (channel, probe, keyboard) = CreateFreshKeyboard();
            _ = channel;
            recoveredKeyboard = keyboard;
            recoveredProbe = probe;
            return new HardwareRecoveryResult(keyboard, new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard));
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
        try
        {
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
            Assert.Equal(TimeSpan.FromSeconds(2), delays[0]);
            await runtime.StopAsync();
        }
        finally
        {
            recoveredProbe?.Dispose();
        }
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
        var (oldChannel, oldProbe, oldKeyboard) = CreateKeyboard();
        using var oldProbeScope = oldProbe;
        _ = oldChannel;
        var logs = new List<string>();
        var delays = new List<TimeSpan>();
        int recoverCalls = 0;
        TongfangKeyboard? recoveredKeyboard = null;
        TongfangProbeResult? recoveredProbe = null;
        HardwareRecoveryResult? Recover(TongfangKeyboard? failed)
        {
            Interlocked.Increment(ref recoverCalls);
            var (channel, probe, keyboard) = CreateFreshKeyboard();
            _ = channel;
            recoveredProbe = probe;
            recoveredKeyboard = keyboard;
            return new HardwareRecoveryResult(keyboard, new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard));
        }

        await using var runtime = CreateRecoverableRuntime(layout, state, oldKeyboard, logs, Recover, delays);
        try
        {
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
        finally
        {
            recoveredProbe?.Dispose();
        }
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
        Assert.False(audio.IsRecording);
        Assert.Equal(0, audio.StartCalls);
        Assert.Equal(0, audio.StopCalls);

        var visible = runtime.GetStateSnapshot();
        visible.Layers.Add(new LayerState { Id = "music", Effect = AudioVizEffect.EffectId, Visible = true });
        runtime.ApplyState(visible);
        Assert.True(audio.IsRecording);
        Assert.Equal(1, audio.StartCalls);
        Assert.Equal(0, audio.StopCalls);

        var hidden = runtime.GetStateSnapshot();
        hidden.Layers.First(l => l.Id == "music").Visible = false;
        runtime.ApplyState(hidden);
        Assert.False(audio.IsRecording);
        Assert.Equal(1, audio.StopCalls);

        var shown = runtime.GetStateSnapshot();
        shown.Layers.First(l => l.Id == "music").Visible = true;
        runtime.ApplyState(shown);
        Assert.True(audio.IsRecording);
        Assert.Equal(2, audio.StartCalls);

        var removed = runtime.GetStateSnapshot();
        removed.Layers.RemoveAll(l => l.Effect == AudioVizEffect.EffectId);
        runtime.ApplyState(removed);
        Assert.False(audio.IsRecording);
        Assert.Equal(2, audio.StopCalls);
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var _ = probe;
        var events = new List<bool>();
        var logs = new List<string>();
        var source = new FakeAcpiKeyEventSource();
        await using var runtime = CreateRuntime(keyboard, () => false, events, logs, source, HotkeyConfig.CreateDefault());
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var probeScope = probe;
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = layout,
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Keyboard = keyboard,
            Pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard),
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
        Assert.Equal("fw-2", keyboard.State.ActivePreset);
        Assert.True(channel.SnapshotFeatureWrites().Length > 0);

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
        Assert.Equal("fw-2", keyboard.State.ActivePreset);
        Assert.False(keyboard.SoftwareStreaming);
        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            Assert.Equal("FirmwareNative", doc.RootElement.GetProperty("state").GetProperty("runMode").GetString());
            Assert.Equal("fw-2", doc.RootElement.GetProperty("firmware").GetProperty("activePreset").GetString());
        }
        int outputsAfterSwitch = channel.SnapshotOutputWrites().Length;
        await Task.Delay(300);
        Assert.Equal(outputsAfterSwitch, channel.SnapshotOutputWrites().Length);
        Assert.False(keyboard.SoftwareStreaming);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwarePreset_SwitchFailure_RollsBackToSoftwareMode()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var (channel, probe, keyboard) = CreateKeyboard();
        using var probeScope = probe;
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = layout,
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Keyboard = keyboard,
            Pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard),
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        Assert.Equal("fw-3", keyboard.State.ActivePreset);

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
        Assert.Equal("fw-3", keyboard.State.ActivePreset);
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            Assert.Equal("ActiveSoftware", doc.RootElement.GetProperty("state").GetProperty("runMode").GetString());
            Assert.Equal("fw-3", doc.RootElement.GetProperty("firmware").GetProperty("activePreset").GetString());
        }
        Assert.True(channel.SnapshotFeatureWrites().Length > 0);
        await server.StopAsync();
    }

    [Fact]
    public async Task Server_FirmwareSave_WritesCustomFrameAndEntersFirmwareMode()
    {
        using var marker = new TempMarkerScope();
        var layout = TestLayouts.Generic();
        var (channel, probe, keyboard) = CreateKeyboard();
        using var probeScope = probe;
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = layout,
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Keyboard = keyboard,
            Pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard),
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
        Assert.Equal("fw-3", keyboard.State.ActivePreset);

        int featureMark = channel.SnapshotFeatureWrites().Length;
        using (var ok = await PostAsync("test-token", "{\"persist\":true}"))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            using var body = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.GetProperty("persist").GetBoolean());
        }
        Assert.False(keyboard.SoftwareStreaming);
        Assert.Equal("fw-51", keyboard.State.ActivePreset);
        Assert.Contains(channel.SnapshotFeatureWrites().Skip(featureMark), w => w.Length >= 9 && w[1] == 8 && w[2] == 2 && w[3] == 51 && w[8] == 1);
        using (var stateResp = await http.GetAsync(server.Url + "/api/state"))
        {
            using var doc = JsonDocument.Parse(await stateResp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            Assert.Equal("FirmwareNative", root.GetProperty("state").GetProperty("runMode").GetString());
            Assert.Equal("fw-51", root.GetProperty("firmware").GetProperty("activePreset").GetString());
        }
        int outputsAfterSave = channel.SnapshotOutputWrites().Length;
        await Task.Delay(300);
        Assert.Equal(outputsAfterSave, channel.SnapshotOutputWrites().Length);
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

        var fake = new FakeFirmwareController
        {
            State = new FirmwareState(true, true, false, "fw-2", [new FirmwarePreset("fw-2", "呼吸")]),
        };
        await using var persistServer = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Firmware = fake,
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
        Assert.Equal(0, fake.SaveCalls);
        await persistServer.StopAsync();
    }

    [Fact]
    public async Task Runtime_SaveFirmwareFrame_FromFirmwareModeSnapshotsConfiguredSoftwareFrame()
    {
        var fake = new FakeFirmwareController
        {
            State = new FirmwareState(true, true, true, "fw-2", [new FirmwarePreset("fw-2", "呼吸")]),
        };
        await using var runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = TestLayouts.Generic(),
            State = DefaultState.Create(),
            Firmware = fake,
        });
        runtime.Start();
        Assert.Equal(FirmwareOperationStatus.Ok, runtime.SwitchFirmwarePreset("fw-2", false));
        Assert.Equal(RunMode.FirmwareNative, runtime.GetStateSnapshot().RunMode);
        Assert.Equal(FirmwareOperationStatus.Ok, runtime.SaveFirmwareFrame(false));
        Assert.NotNull(fake.LastFrame);
        Assert.Contains(fake.LastFrame!, b => b != 0);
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
            Hotkeys = HotkeyConfig.CreateDefault(),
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
            Hotkeys = HotkeyConfig.CreateDefault(),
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
        var (channel, probe, keyboard) = CreateKeyboard();
        using var probeScope = probe;
        await using var server = new TopLapRgbServer(new TopLapRgbServerOptions
        {
            Layout = layout,
            State = DefaultState.Create(),
            Token = "test-token",
            ServeEmbeddedUi = false,
            Keyboard = keyboard,
            Pipeline = new TongfangOutputPipeline(layout, HwCapability.PerKey, keyboard),
        });
        await server.StartAsync();
        Assert.True(await WaitUntil(() => keyboard.SoftwareStreaming, 2000));
        using var ws = new ClientWebSocket();
        string wsUrl = server.Url.Replace("http://", "ws://", StringComparison.Ordinal) + "/ws?token=test-token";
        await ws.ConnectAsync(new Uri(wsUrl), CancellationToken.None);
        byte[] frame = await ReceiveUntilAsync(ws, m => m.Length > 0 && m[0] == 0x01, 3000);
        Assert.Equal(1 + layout.Leds.Length * 3, frame.Length);

        channel.FailWrites = true;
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
            var read = HotkeyConfigJson.ReadFromStateFile(nested, logs.Add);
            Assert.Equal(10, read.BrightnessStepPercent);
            Assert.Equal(2, read.Bindings!.Count);
            Assert.Equal(200, read.Bindings[0].Code);
            Assert.Equal(HotkeyAction.BrightnessUp, read.Bindings[1].Action);

            string existing = Path.Combine(dir, "existing.json");
            File.WriteAllText(existing, "{\"layoutId\":\"generic\",\"state\":{\"brightness\":0.4}}");
            HotkeyConfigJson.WriteHotkeysToStateFile(existing, config, logs.Add);
            using (var doc = JsonDocument.Parse(File.ReadAllText(existing)))
            {
                Assert.Equal("generic", doc.RootElement.GetProperty("layoutId").GetString());
                Assert.Equal(0.4, doc.RootElement.GetProperty("state").GetProperty("brightness").GetDouble());
                Assert.Equal(10, doc.RootElement.GetProperty("hotkeys").GetProperty("brightnessStepPercent").GetInt32());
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

    private sealed class FakeFirmwareController : IFirmwareController, IFirmwareFrameWriter
    {
        public required FirmwareState State { get; init; }
        public HardwareCapabilityReport Capabilities { get; } = new(HwCapability.PerKey, true, true, true, false);
        public int SaveCalls { get; private set; }
        public byte[]? LastFrame { get; private set; }
        public bool LastPersist { get; private set; }

        public bool SwitchPreset(string presetId, bool persist)
        {
            LastPersist = persist;
            return true;
        }

        public bool SaveStaticFrame(ReadOnlySpan<byte> frame512, bool persist)
        {
            SaveCalls++;
            LastPersist = persist;
            LastFrame = frame512.ToArray();
            return true;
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
}
