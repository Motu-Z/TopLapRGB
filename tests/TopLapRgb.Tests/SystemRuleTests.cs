using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;
using Xunit;

namespace TopLapRgb.Tests;

public class SystemRuleTests
{
    private sealed class FakeSignalSource : ISignalSource
    {
        public int Reads;
        public double? Battery = 10;
        public string? BatteryState = "dc";
        public double? Cpu = 0;
        public double? Memory = 0;

        public IReadOnlyList<MetricDescriptor> Metrics { get; } =
        [
            new("system.battery.percent", "system", "电源", "电池电量", "%", 0, 100),
            new("system.cpu.usage", "system", "性能", "CPU 占用", "%", 0, 100),
            new("system.ram.usage", "system", "性能", "内存占用", "%", 0, 100),
        ];

        public IReadOnlyList<SignalEventDescriptor> Events { get; } =
        [
            new("system.power", "system", "电源", "电源切换"),
        ];

        public bool TryRead(string metricId, out MetricSample sample)
        {
            Interlocked.Increment(ref Reads);
            double? value = metricId switch
            {
                "system.battery.percent" => Battery,
                "system.cpu.usage" => Cpu,
                "system.ram.usage" => Memory,
                _ => null,
            };
            if (value.HasValue)
            {
                sample = new MetricSample(metricId, value.Value, metricId == "system.battery.percent" ? BatteryState : null);
                return true;
            }
            sample = default;
            return false;
        }
    }

    private sealed class FakeReader : ISignalReader
    {
        public Dictionary<string, MetricSample> Samples { get; } = new(StringComparer.Ordinal);

        public MetricSample? Current(string metricId) =>
            Samples.TryGetValue(metricId, out MetricSample sample) ? sample : null;
    }

    private static LightingStateDocument CreateDocument(ILightingDevice device, KeyboardLayout layout, List<SystemRule>? rules)
    {
        var state = DefaultState.Create();
        state.RunMode = RunMode.ActiveSoftware;
        var document = new LightingStateDocument
        {
            Global = new GlobalLightingState
            {
                Lifecycle = AppLifecycle.Active,
                SystemRules = rules ?? new List<SystemRule>(),
            },
        };
        document.Devices[device.Key.Value] = new DeviceLightingState
        {
            Enabled = true,
            LayoutId = layout.Id,
            SyncMode = "independent",
            CoordRect = new CoordRect(),
            Brightness = 1,
            ControlSource = DeviceControlSource.Software,
            TargetFps = 15,
            Layers = state.Layers,
        };
        return document;
    }

    private static TopLapRgbRuntime CreateRuntime(LightingStateDocument document, ISignalSource source, HotkeyConfig? hotkeys = null)
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        return new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = document,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            FrameDemand = () => false,
            SignalSource = source,
            Hotkeys = hotkeys,
            Log = _ => { },
        });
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

    [Fact]
    public void SignalSource_RegistersNamespacedMetricsAndEvents()
    {
        var source = new WindowsSystemMetricSource();
        Assert.Contains(source.Metrics, m => m.Id == "system.battery.percent" && m.Unit == "%");
        Assert.Contains(source.Metrics, m => m.Id == "system.cpu.usage");
        Assert.Contains(source.Metrics, m => m.Id == "system.ram.usage");
        Assert.All(source.Metrics, m => Assert.True(SignalNamespaces.IsValidId(m.Id, m.Source)));
        Assert.All(source.Events, e => Assert.True(SignalNamespaces.IsValidId(e.Id, e.Source)));
        Assert.Contains(source.Events, e => e.Id == "system.power");

        Assert.False(SignalNamespaces.IsValidId("battery"));
        Assert.False(SignalNamespaces.IsValidId("system"));
        Assert.False(SignalNamespaces.IsValidId("mrt.perf_mode", "system"));
        Assert.True(SignalNamespaces.IsValidId("mrt.perf_mode", "mrt"));
    }

    [Fact]
    public void Evaluator_DebouncesGlitchAndTriggersSustainedCondition()
    {
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "low-battery",
                Enabled = true,
                Trigger = SystemRuleOptions.TriggerMetric,
                Metric = SystemRuleOptions.MetricBattery,
                Operator = SystemRuleOptions.OperatorLt,
                Threshold = 20,
                DurationSeconds = 3,
                EffectId = "breathing",
            },
        };
        var evaluator = new SystemRuleEvaluator();
        double battery = 10;
        MetricSample? Read(string id) => id == SystemRuleOptions.MetricBattery ? new MetricSample(id, battery, "dc") : null;

        Assert.Null(evaluator.Observe(rules, Read, 100.0));
        Assert.Null(evaluator.Observe(rules, Read, 101.0));
        battery = 60;
        Assert.Null(evaluator.Observe(rules, Read, 101.5));
        battery = 10;
        Assert.Null(evaluator.Observe(rules, Read, 102.0));
        Assert.Null(evaluator.Observe(rules, Read, 104.9));
        var target = evaluator.Observe(rules, Read, 105.0);
        Assert.NotNull(target);
        Assert.Equal("low-battery", target!.RuleId);
        Assert.Equal("breathing", target.EffectId);

        battery = 50;
        Assert.Null(evaluator.Observe(rules, Read, 106.0));
        Assert.Null(evaluator.ActiveRuleId);
    }

    [Fact]
    public void Evaluator_RespectsOperatorBoundsAndDisabledRules()
    {
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "disabled",
                Enabled = false,
                Trigger = SystemRuleOptions.TriggerMetric,
                Metric = SystemRuleOptions.MetricCpu,
                Operator = SystemRuleOptions.OperatorGte,
                Threshold = 50,
                DurationSeconds = 0,
                EffectId = "static-solid",
            },
            new()
            {
                Id = "cpu-high",
                Enabled = true,
                Trigger = SystemRuleOptions.TriggerMetric,
                Metric = SystemRuleOptions.MetricMemory,
                Operator = SystemRuleOptions.OperatorGte,
                Threshold = 80,
                DurationSeconds = 0,
                EffectId = "static-solid",
            },
        };
        var evaluator = new SystemRuleEvaluator();
        MetricSample? Read(string id) => id == SystemRuleOptions.MetricMemory ? new MetricSample(id, 80) : new MetricSample(id, 100);
        var target = evaluator.Observe(rules, Read, 0);
        Assert.NotNull(target);
        Assert.Equal("cpu-high", target!.RuleId);

        MetricSample? LowMemory(string id) => id == SystemRuleOptions.MetricMemory ? new MetricSample(id, 79.9) : new MetricSample(id, 100);
        Assert.Null(evaluator.Observe(rules, LowMemory, 1));
    }

    [Fact]
    public void Normalizer_ClampsPaletteRejectsUnknownEffectAndLimitsFields()
    {
        var nineColors = string.Join(",", Enumerable.Range(0, 9).Select(i => $"#10{i:x2}00"));
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "",
                Enabled = true,
                Metric = "weird",
                Operator = "nope",
                Threshold = 250,
                DurationSeconds = -10,
                ActionSeconds = 999,
                Composition = "weird",
                Dim = 5,
                EffectId = "static-gradient",
                Params = new Dictionary<string, string> { ["palette"] = nineColors, ["speed"] = "9.0" },
            },
            new()
            {
                Id = "bad-effect",
                Enabled = true,
                Metric = "cpu",
                Operator = "gte",
                Threshold = 50,
                DurationSeconds = 1,
                EffectId = "no-such-effect",
            },
            new()
            {
                Id = "bad-effect",
                Enabled = false,
                Metric = "battery",
                Operator = "lt",
                Threshold = 20,
                DurationSeconds = 5,
                EffectId = "breathing",
                Params = new Dictionary<string, string> { ["speed"] = "9.0" },
            },
        };

        var normalized = SystemRuleNormalizer.Normalize(rules);
        Assert.Equal(2, normalized.Count);
        Assert.Equal("rule-1", normalized[0].Id);
        Assert.Equal(SystemRuleOptions.MetricBattery, normalized[0].Metric);
        Assert.Equal(SystemRuleOptions.OperatorLt, normalized[0].Operator);
        Assert.Equal(SystemRuleOptions.LifecycleHold, normalized[0].Lifecycle);
        Assert.Equal(SystemRuleOptions.MaxActionSeconds, normalized[0].ActionSeconds);
        Assert.Equal(SystemRuleOptions.CompositionReplace, normalized[0].Composition);
        Assert.Equal(1, normalized[0].Dim);
        Assert.Equal(100, normalized[0].Threshold);
        Assert.Equal(0, normalized[0].DurationSeconds);
        Assert.Equal("static-gradient", normalized[0].EffectId);
        var paletteColors = normalized[0].Params!["palette"].Split(',');
        Assert.Equal(EffectPackRules.MaxPaletteColors, paletteColors.Length);
        Assert.DoesNotContain("", paletteColors);

        Assert.Equal("bad-effect", normalized[1].Id);
        Assert.Equal("breathing", normalized[1].EffectId);
        Assert.False(normalized[1].Enabled);
        Assert.Equal(SystemRuleOptions.MetricBattery, normalized[1].Metric);
        Assert.Equal("2", normalized[1].Params!["speed"]);

        var global = new GlobalLightingState { SystemRules = rules };
        LightingStateNormalizer.NormalizeGlobal(global);
        Assert.Equal(2, global.SystemRules.Count);
    }

    [Fact]
    public void Normalizer_EnforcesSignalNamespacesForRules()
    {
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "event-bad",
                Trigger = SystemRuleOptions.TriggerEvent,
                EventId = "noseparator",
                EffectId = "breathing",
            },
            new()
            {
                Id = "event-ok",
                Trigger = SystemRuleOptions.TriggerEvent,
                EventId = "MRT.Perf_Mode",
                EventValue = "turbo",
                Lifecycle = SystemRuleOptions.LifecycleOnce,
                ActionSeconds = 30,
                EffectId = "breathing",
                Composition = SystemRuleOptions.CompositionOverlay,
                Dim = 0.3,
            },
            new()
            {
                Id = "metric-custom",
                Trigger = SystemRuleOptions.TriggerMetric,
                Metric = "custom.temp",
                Operator = SystemRuleOptions.OperatorGte,
                Threshold = 70,
                EffectId = "static-solid",
            },
        };

        var normalized = SystemRuleNormalizer.Normalize(rules);
        Assert.Equal(2, normalized.Count);
        Assert.Equal("event-ok", normalized[0].Id);
        Assert.Equal(SystemRuleOptions.TriggerEvent, normalized[0].Trigger);
        Assert.Equal("mrt.perf_mode", normalized[0].EventId);
        Assert.Equal(SystemRuleOptions.LifecycleOnce, normalized[0].Lifecycle);
        Assert.Equal(30, normalized[0].ActionSeconds);
        Assert.Equal(SystemRuleOptions.CompositionOverlay, normalized[0].Composition);
        Assert.Equal(0.3, normalized[0].Dim);
        Assert.Equal("custom.temp", normalized[1].Metric);
        Assert.Equal(SystemRuleOptions.TriggerMetric, normalized[1].Trigger);
    }

    [Fact]
    public void StateFile_RoundTripsSystemRulesAndPeekSeconds()
    {
        string path = Path.Combine(Path.GetTempPath(), $"tlr-rule-{Guid.NewGuid():N}.json");
        try
        {
            var document = new LightingStateDocument
            {
                Global = new GlobalLightingState
                {
                    SystemRules =
                    [
                        new SystemRule
                        {
                            Id = "cpu-high",
                            Enabled = true,
                            Trigger = SystemRuleOptions.TriggerMetric,
                            Metric = SystemRuleOptions.MetricCpu,
                            Operator = SystemRuleOptions.OperatorGte,
                            Threshold = 70,
                            DurationSeconds = 2,
                            EffectId = "breathing",
                            Lifecycle = SystemRuleOptions.LifecycleOnce,
                            ActionSeconds = 8,
                            Composition = SystemRuleOptions.CompositionOverlay,
                            Dim = 0.25,
                            Params = new Dictionary<string, string> { ["speed"] = "1.5" },
                        },
                        new SystemRule
                        {
                            Id = "mrt-turbo",
                            Enabled = true,
                            Trigger = SystemRuleOptions.TriggerEvent,
                            EventId = "mrt.perf_mode",
                            EventValue = "turbo",
                            EffectId = "system-status",
                            Lifecycle = SystemRuleOptions.LifecycleOnce,
                            ActionSeconds = 6,
                        },
                    ],
                },
            };
            document.Devices["default"] = new DeviceLightingState { Layers = DefaultState.Create().Layers };
            var hotkeys = new HotkeyConfig
            {
                Enabled = true,
                SystemPeekSeconds = 7,
                Bindings = [],
                GlobalBindings = [new GlobalHotkeyBinding { Modifiers = 3, VirtualKey = 0x70, Action = HotkeyAction.PeekSystemRule }],
            };
            HotkeyConfigJson.WriteStateFile(path, document, hotkeys);

            var read = HotkeyConfigJson.ReadStateDocument(path, null, ["default"]);
            Assert.Equal(2, read.Global.SystemRules.Count);
            Assert.Equal("cpu-high", read.Global.SystemRules[0].Id);
            Assert.Equal(SystemRuleOptions.MetricCpu, read.Global.SystemRules[0].Metric);
            Assert.Equal(70, read.Global.SystemRules[0].Threshold);
            Assert.Equal("1.5", read.Global.SystemRules[0].Params!["speed"]);
            Assert.Equal(SystemRuleOptions.CompositionOverlay, read.Global.SystemRules[0].Composition);
            Assert.Equal(8, read.Global.SystemRules[0].ActionSeconds);
            Assert.Equal("mrt.perf_mode", read.Global.SystemRules[1].EventId);
            Assert.Equal("turbo", read.Global.SystemRules[1].EventValue);
            var readHotkeys = HotkeyConfigJson.ReadFromStateFile(path);
            Assert.Equal(7, readHotkeys.SystemPeekSeconds);
            Assert.Contains(readHotkeys.GlobalBindings!, b => b.Action == HotkeyAction.PeekSystemRule);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Runtime_NoEnabledRulesAndNoPeek_DoesNotSampleMetrics()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        var source = new FakeSignalSource();
        var hotkeys = new HotkeyConfig { Enabled = true, SystemPeekSeconds = 1, Bindings = [], GlobalBindings = [] };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, null), source, hotkeys);
        runtime.Start();
        await Task.Delay(1300);
        Assert.Equal(0, source.Reads);
        Assert.Equal(ActiveLightSource.Base, runtime.CurrentLightSource);

        runtime.HandleGlobalHotkey(HotkeyAction.PeekSystemRule);
        Assert.Equal(ActiveLightSource.HotkeyPeek, runtime.CurrentLightSource);
        Assert.True(await WaitUntil(() => runtime.CurrentLightSource == ActiveLightSource.Base, 2500));
        int reads = Interlocked.CompareExchange(ref source.Reads, 0, 0);
        Assert.True(reads > 0);
        await Task.Delay(1300);
        Assert.True(Interlocked.CompareExchange(ref source.Reads, 0, 0) <= reads + 4);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_ThresholdRuleOverridesBaseAndReleases()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        var source = new FakeSignalSource { Battery = 10, BatteryState = "dc" };
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "low-battery",
                Enabled = true,
                Trigger = SystemRuleOptions.TriggerMetric,
                Metric = SystemRuleOptions.MetricBattery,
                Operator = SystemRuleOptions.OperatorLt,
                Threshold = 20,
                DurationSeconds = 0,
                EffectId = "breathing",
            },
        };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, rules), source);
        runtime.Start();
        Assert.True(await WaitUntil(() => runtime.CurrentLightSource == ActiveLightSource.ThresholdRule, 2000));
        Assert.True(source.Reads > 0);
        var layers = runtime.GetStateSnapshot().Layers;
        Assert.Single(layers);
        Assert.Equal("breathing", layers[0].Effect);
        Assert.Equal("system-rule", layers[0].Id);

        var next = runtime.GetGlobalStateSnapshot();
        next.SystemRules[0].Enabled = false;
        runtime.ApplyGlobalState(next);
        Assert.Equal(ActiveLightSource.Base, runtime.CurrentLightSource);
        Assert.Equal("wave", runtime.GetStateSnapshot().Layers[0].Effect);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_OverlayCompositionKeepsBaseAndAddsBackdropDim()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        var source = new FakeSignalSource { Battery = 10, BatteryState = "dc" };
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "low-battery-overlay",
                Enabled = true,
                Trigger = SystemRuleOptions.TriggerMetric,
                Metric = SystemRuleOptions.MetricBattery,
                Operator = SystemRuleOptions.OperatorLt,
                Threshold = 20,
                DurationSeconds = 0,
                EffectId = "system-status",
                Params = new Dictionary<string, string> { ["mode"] = "bar", ["metric"] = SystemRuleOptions.MetricBattery },
                Lifecycle = SystemRuleOptions.LifecycleHold,
                Composition = SystemRuleOptions.CompositionOverlay,
                Dim = 0.2,
            },
        };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, rules), source);
        runtime.Start();
        Assert.True(await WaitUntil(() => runtime.CurrentLightSource == ActiveLightSource.ThresholdRule, 2000));
        var layers = runtime.GetStateSnapshot().Layers;
        Assert.Contains(layers, l => l.Id == "system-rule" && l.Effect == "system-status");
        Assert.Contains(layers, l => l.Id == "system-dim" && l.Params!["color"] == "#000000");
        Assert.Contains(layers, l => l.Effect == "wave");
        var dim = layers.First(l => l.Id == "system-dim");
        Assert.InRange(dim.Opacity, 0.19, 0.21);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_TimedPeekExpiresAndManualSwitchInterruptsOverride()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        var source = new FakeSignalSource { Battery = 80, BatteryState = "ac" };
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "low-battery",
                Enabled = true,
                Trigger = SystemRuleOptions.TriggerMetric,
                Metric = SystemRuleOptions.MetricBattery,
                Operator = SystemRuleOptions.OperatorLt,
                Threshold = 20,
                DurationSeconds = 0,
                EffectId = "breathing",
            },
        };
        var hotkeys = new HotkeyConfig { Enabled = true, SystemPeekSeconds = 1, Bindings = [], GlobalBindings = [] };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, rules), source, hotkeys);
        runtime.Start();
        Assert.True(await WaitUntil(() => source.Reads > 0, 2000));

        runtime.HandleGlobalHotkey(HotkeyAction.PeekSystemRule);
        Assert.Equal(ActiveLightSource.HotkeyPeek, runtime.CurrentLightSource);
        Assert.Contains(runtime.GetStateSnapshot().Layers, l => l.Id == "system-rule" && l.Effect == "system-status");
        Assert.True(await WaitUntil(() => runtime.CurrentLightSource == ActiveLightSource.Base, 2500));
        Assert.True(await WaitUntil(() => runtime.GetStateSnapshot().Layers.All(l => l.Id is not ("system-rule" or "system-dim")), 1000));
        Assert.Contains(runtime.GetStateSnapshot().Layers, l => l.Effect == "wave");

        // 持续切换态下，手动切换设备灯效立即收回控制权。
        runtime.HandleGlobalHotkey(HotkeyAction.ToggleSystemRule);
        Assert.Equal(ActiveLightSource.HotkeyToggle, runtime.CurrentLightSource);
        Assert.Contains(runtime.GetStateSnapshot().Layers, l => l.Id == "system-rule" && l.Effect == "system-status");
        var changed = runtime.GetDeviceViews()[0].State;
        changed.Layers = new List<LayerState>
        {
            new()
            {
                Id = "manual",
                Effect = "static-solid",
                Visible = true,
                Blend = "Normal",
                Opacity = 1,
                LumaKey = false,
                Params = new Dictionary<string, string> { ["color"] = "#ffffff" },
            },
        };
        Assert.True(runtime.ApplyDeviceState(device.Key.Value, changed));
        Assert.Equal(ActiveLightSource.Base, runtime.CurrentLightSource);
        var after = runtime.GetStateSnapshot().Layers;
        Assert.Single(after);
        Assert.Equal("static-solid", after[0].Effect);
        Assert.Equal("manual", after[0].Id);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_TogglePeekOverThresholdFallsBackToThresholdRule()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        var source = new FakeSignalSource { Battery = 10, BatteryState = "dc" };
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "low-battery",
                Enabled = true,
                Trigger = SystemRuleOptions.TriggerMetric,
                Metric = SystemRuleOptions.MetricBattery,
                Operator = SystemRuleOptions.OperatorLt,
                Threshold = 20,
                DurationSeconds = 0,
                EffectId = "static-solid",
                Params = new Dictionary<string, string> { ["color"] = "#ff8800" },
            },
            new()
            {
                Id = "peek-cpu",
                Enabled = true,
                Trigger = SystemRuleOptions.TriggerMetric,
                Metric = SystemRuleOptions.MetricCpu,
                Operator = SystemRuleOptions.OperatorGte,
                Threshold = 90,
                DurationSeconds = 0,
                EffectId = "breathing",
            },
        };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, rules), source);
        runtime.Start();
        Assert.True(await WaitUntil(() => runtime.CurrentLightSource == ActiveLightSource.ThresholdRule, 2000));
        runtime.HandleGlobalHotkey(HotkeyAction.ToggleSystemRule);
        Assert.Equal(ActiveLightSource.HotkeyToggle, runtime.CurrentLightSource);
        Assert.Equal("system-status", runtime.CurrentSystemTarget!.EffectId);
        runtime.HandleGlobalHotkey(HotkeyAction.ToggleSystemRule);
        Assert.Equal(ActiveLightSource.ThresholdRule, runtime.CurrentLightSource);
        Assert.Equal("low-battery", runtime.CurrentSystemTarget!.RuleId);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_TimedPeekExpiresUnderStaticHoldAndRestoresBase()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        var source = new FakeSignalSource { Battery = 60, BatteryState = "dc", Cpu = 20, Memory = 40 };
        var hotkeys = new HotkeyConfig { Enabled = true, SystemPeekSeconds = 1, Bindings = [], GlobalBindings = [] };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, null), source, hotkeys);
        runtime.Start();
        await Task.Delay(120);

        runtime.HandleGlobalHotkey(HotkeyAction.PeekSystemRule);
        Assert.Equal(ActiveLightSource.HotkeyPeek, runtime.CurrentLightSource);
        Assert.Contains(runtime.GetStateSnapshot().Layers, l => l.Id == "system-rule" && l.Effect == "system-status");

        Assert.True(await WaitUntil(() => runtime.CurrentLightSource == ActiveLightSource.Base, 2500));
        Assert.True(await WaitUntil(() => runtime.GetStateSnapshot().Layers.All(l => l.Id is not ("system-rule" or "system-dim")), 1500));
        Assert.Equal("wave", runtime.GetStateSnapshot().Layers[0].Effect);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_PeekHotkeyAgainExitsImmediately()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        var source = new FakeSignalSource { Battery = 50, BatteryState = "dc" };
        var hotkeys = new HotkeyConfig { Enabled = true, SystemPeekSeconds = 30, Bindings = [], GlobalBindings = [] };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, null), source, hotkeys);
        runtime.Start();
        runtime.HandleGlobalHotkey(HotkeyAction.PeekSystemRule);
        Assert.Equal(ActiveLightSource.HotkeyPeek, runtime.CurrentLightSource);
        runtime.HandleGlobalHotkey(HotkeyAction.PeekSystemRule);
        Assert.Equal(ActiveLightSource.Base, runtime.CurrentLightSource);
        Assert.Equal("wave", runtime.GetStateSnapshot().Layers[0].Effect);
        Assert.DoesNotContain(runtime.GetStateSnapshot().Layers, l => l.Id == "system-rule");
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_EventRulePlaysEffectThenFadesBackToBase()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        var source = new FakeSignalSource();
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "mrt-turbo",
                Enabled = true,
                Trigger = SystemRuleOptions.TriggerEvent,
                EventId = "mrt.perf_mode",
                EventValue = "turbo",
                EffectId = "breathing",
                Lifecycle = SystemRuleOptions.LifecycleOnce,
                ActionSeconds = 1,
                Composition = SystemRuleOptions.CompositionReplace,
            },
        };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, rules), source);
        runtime.Start();
        await Task.Delay(80);
        runtime.EmitEvent("mrt.perf_mode", "silent");
        Assert.Equal(ActiveLightSource.Base, runtime.CurrentLightSource);

        runtime.EmitEvent("mrt.perf_mode", "turbo");
        Assert.Equal(ActiveLightSource.EventFeedback, runtime.CurrentLightSource);
        Assert.Equal("breathing", runtime.GetStateSnapshot().Layers[0].Effect);
        Assert.True(await WaitUntil(() => runtime.CurrentLightSource == ActiveLightSource.Base, 2500));
        Assert.True(await WaitUntil(() => runtime.GetStateSnapshot().Layers[0].Effect == "wave", 1500));
        await runtime.StopAsync();
    }

    private static RgbColor[] RenderStatus(KeyboardLayout layout, ISignalReader reader, Dictionary<string, string> overrides)
    {
        var fx = new SystemStatusEffect();
        fx.AttachLayout(layout.Leds, 0);
        fx.Configure(new ParamReader(fx.Schema, overrides));
        var frame = new RgbColor[layout.Leds.Length];
        fx.Render(frame, new EffectContext(0, 0.016f, layout.Leds, signals: reader));
        return frame;
    }

    private static RgbColor Led(RgbColor[] frame, KeyboardLayout layout, string id)
    {
        int index = Array.FindIndex(layout.Leds, l => l.Id == id);
        Assert.True(index >= 0, "missing key " + id);
        return frame[index];
    }

    [Fact]
    public void SystemStatusEffect_BarInterpolatesLastCellAndUnusedKeysTransparent()
    {
        var layout = TestLayouts.Generic();
        var reader = new FakeReader();
        reader.Samples[SystemRuleOptions.MetricCpu] = new MetricSample(SystemRuleOptions.MetricCpu, 43);
        var frame = RenderStatus(layout, reader, new Dictionary<string, string>
        {
            ["mode"] = SystemStatusEffect.ModeBar,
            ["metric"] = SystemRuleOptions.MetricCpu,
        });

        var d1 = Led(frame, layout, "D1");
        var d5 = Led(frame, layout, "D5");
        var d6 = Led(frame, layout, "D6");
        Assert.Equal(255, d1.A);
        Assert.True(IsCyan(d1));
        Assert.Equal(255, d5.A);
        Assert.InRange(d5.R, 10, 20);
        Assert.True(d5.R < d1.R);
        Assert.Equal(0, d6.A);
        Assert.Equal(0, Led(frame, layout, "Esc").A);
        Assert.Equal(0, Led(frame, layout, "Q").A);
        Assert.Equal(0, Led(frame, layout, "A").A);
        Assert.Equal(0, Led(frame, layout, "Z").A);
    }

    [Fact]
    public void SystemStatusEffect_MapsCustomRange()
    {
        var layout = TestLayouts.Generic();
        var reader = new FakeReader();
        reader.Samples[SystemRuleOptions.MetricCpu] = new MetricSample(SystemRuleOptions.MetricCpu, 80);
        var frame = RenderStatus(layout, reader, new Dictionary<string, string>
        {
            ["mode"] = SystemStatusEffect.ModeBar,
            ["metric"] = SystemRuleOptions.MetricCpu,
            ["min"] = "0",
            ["max"] = "160",
            ["warnAt"] = "99",
            ["criticalAt"] = "100",
        });
        Assert.Equal(255, Led(frame, layout, "D5").A);
        Assert.True(IsCyan(Led(frame, layout, "D5")));
        Assert.Equal(0, Led(frame, layout, "D6").A);
    }

    [Fact]
    public void SystemStatusEffect_DashboardKeepsGpuRowAndUnusedKeysTransparent()
    {
        var layout = TestLayouts.Generic();
        var reader = new FakeReader();
        reader.Samples[SystemRuleOptions.MetricBattery] = new MetricSample(SystemRuleOptions.MetricBattery, 80, "ac");
        reader.Samples[SystemRuleOptions.MetricCpu] = new MetricSample(SystemRuleOptions.MetricCpu, 30);
        reader.Samples[SystemRuleOptions.MetricMemory] = new MetricSample(SystemRuleOptions.MetricMemory, 40);
        var frame = RenderStatus(layout, reader, new Dictionary<string, string>
        {
            ["mode"] = SystemStatusEffect.ModeDashboard,
        });

        foreach (string id in new[] { "A", "S", "D", "F", "G", "H", "J", "K", "L", "Semicolon" })
            Assert.Equal(0, Led(frame, layout, id).A);
        Assert.Equal(255, Led(frame, layout, "D1").A);
        Assert.True(IsIce(Led(frame, layout, "D1")));
        Assert.Equal(255, Led(frame, layout, "Q").A);
        Assert.True(IsCyan(Led(frame, layout, "Q")));
        Assert.Equal(255, Led(frame, layout, "Z").A);
        Assert.True(IsMint(Led(frame, layout, "Z")));
        Assert.Equal(0, Led(frame, layout, "Esc").A);
        Assert.Equal(0, Led(frame, layout, "Space").A);
    }

    [Fact]
    public void SystemStatusEffect_EmptyRowStaysTransparentAndMissingRowFallsBackToDefault()
    {
        var layout = TestLayouts.Generic();
        var reader = new FakeReader();
        reader.Samples[SystemRuleOptions.MetricBattery] = new MetricSample(SystemRuleOptions.MetricBattery, 80, "ac");
        reader.Samples[SystemRuleOptions.MetricCpu] = new MetricSample(SystemRuleOptions.MetricCpu, 30);
        reader.Samples[SystemRuleOptions.MetricMemory] = new MetricSample(SystemRuleOptions.MetricMemory, 40);
        var frame = RenderStatus(layout, reader, new Dictionary<string, string>
        {
            ["mode"] = SystemStatusEffect.ModeDashboard,
            ["row4"] = "",
        });

        // row4 显式空串：Z–/ 保持透明，不回退到默认内存指标。
        Assert.Equal(0, Led(frame, layout, "Z").A);
        Assert.Equal(255, Led(frame, layout, "D1").A);
        Assert.Equal(255, Led(frame, layout, "Q").A);

        // row3 键缺失：回退 schema 默认（gpu 无样本则透明），row4 缺失回退默认 memory。
        var frame2 = RenderStatus(layout, reader, new Dictionary<string, string>
        {
            ["mode"] = SystemStatusEffect.ModeDashboard,
        });
        Assert.Equal(255, Led(frame2, layout, "Z").A);
    }

    [Fact]
    public void SystemStatusEffect_OfflineSignalStaysTransparent()
    {
        var layout = TestLayouts.Generic();
        var reader = new FakeReader();
        var bar = RenderStatus(layout, reader, new Dictionary<string, string>
        {
            ["mode"] = SystemStatusEffect.ModeBar,
            ["metric"] = SystemRuleOptions.MetricGpu,
        });
        Assert.All(bar, c => Assert.Equal(0, c.A));

        var dashboard = RenderStatus(layout, reader, new Dictionary<string, string>
        {
            ["mode"] = SystemStatusEffect.ModeDashboard,
        });
        Assert.All(dashboard, c => Assert.Equal(0, c.A));
    }

    [Fact]
    public void SystemStatusEffect_BatteryAcAndDcColoring()
    {
        var layout = TestLayouts.Generic();
        var ac80 = RenderBattery(layout, 80, "ac");
        Assert.True(IsIce(Led(ac80, layout, "D1")));
        var ac96 = RenderBattery(layout, 96, "ac");
        Assert.True(IsGreen(Led(ac96, layout, "D1")));
        var charging50 = RenderBattery(layout, 50, "charging");
        Assert.True(IsIce(Led(charging50, layout, "D1")));

        var dc80 = RenderBattery(layout, 80, "dc");
        Assert.True(IsGreen(Led(dc80, layout, "D1")));
        var dc30 = RenderBattery(layout, 30, "dc");
        Assert.True(IsAmber(Led(dc30, layout, "D1")));
        var dc15 = RenderBattery(layout, 15, "dc");
        Assert.True(IsRed(Led(dc15, layout, "D1")));
    }

    private static RgbColor[] RenderBattery(KeyboardLayout layout, double value, string state)
    {
        var reader = new FakeReader();
        reader.Samples[SystemRuleOptions.MetricBattery] = new MetricSample(SystemRuleOptions.MetricBattery, value, state);
        return RenderStatus(layout, reader, new Dictionary<string, string>
        {
            ["mode"] = SystemStatusEffect.ModeBar,
            ["metric"] = SystemRuleOptions.MetricBattery,
        });
    }

    private static bool IsIce(RgbColor c) => c.R == 0x7F && c.G == 0xDB && c.B == 0xFF;
    private static bool IsGreen(RgbColor c) => c.R == 0x2E && c.G == 0xE6 && c.B == 0xA6;
    private static bool IsAmber(RgbColor c) => c.R == 0xFF && c.G == 0xB0 && c.B == 0x20;
    private static bool IsRed(RgbColor c) => c.R == 0xFF && c.G == 0x4D && c.B == 0x4D;
    private static bool IsCyan(RgbColor c) => c.R == 0x2F && c.G == 0xD6 && c.B == 0xE8;
    private static bool IsMint(RgbColor c) => c.R == 0x3D && c.G == 0xE2 && c.B == 0x8A;
}
