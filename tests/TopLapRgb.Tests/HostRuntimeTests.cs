using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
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
        await runtime.StopAsync();
    }
}
