using TopLapRgb.Core;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;
using Xunit;

namespace TopLapRgb.Tests;

public class SystemRuleTests
{
    private sealed class FakeMetricSource : ISystemMetricSource
    {
        public int Reads;
        public double? Battery = 10;
        public double? Cpu = 0;
        public double? Memory = 0;

        public bool TryRead(SystemMetric metric, out double value)
        {
            Interlocked.Increment(ref Reads);
            double? v = metric switch
            {
                SystemMetric.Battery => Battery,
                SystemMetric.Cpu => Cpu,
                _ => Memory,
            };
            value = v ?? 0;
            return v.HasValue;
        }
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

    private static TopLapRgbRuntime CreateRuntime(LightingStateDocument document, ISystemMetricSource metrics, HotkeyConfig? hotkeys = null)
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        return new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = document,
            Devices = [new RuntimeDeviceOptions { Device = device, Layout = layout }],
            FrameDemand = () => false,
            SystemMetrics = metrics,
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
    public void Evaluator_DebouncesGlitchAndTriggersSustainedCondition()
    {
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "low-battery",
                Enabled = true,
                Metric = SystemRuleOptions.MetricBattery,
                Operator = SystemRuleOptions.OperatorLt,
                Threshold = 20,
                DurationSeconds = 3,
                EffectId = "breathing",
            },
        };
        var evaluator = new SystemRuleEvaluator();
        double battery = 10;
        double? Read(SystemMetric metric) => metric == SystemMetric.Battery ? battery : null;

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
                Metric = SystemRuleOptions.MetricMemory,
                Operator = SystemRuleOptions.OperatorGte,
                Threshold = 80,
                DurationSeconds = 0,
                EffectId = "static-solid",
            },
        };
        var evaluator = new SystemRuleEvaluator();
        double? Read(SystemMetric metric) => metric == SystemMetric.Memory ? 80 : 100;
        var target = evaluator.Observe(rules, Read, 0);
        Assert.NotNull(target);
        Assert.Equal("cpu-high", target!.RuleId);

        double? LowMemory(SystemMetric metric) => metric == SystemMetric.Memory ? 79.9 : 100;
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
        Assert.Equal(100, normalized[0].Threshold);
        Assert.Equal(0, normalized[0].DurationSeconds);
        Assert.Equal("static-gradient", normalized[0].EffectId);
        var paletteColors = normalized[0].Params!["palette"].Split(',');
        Assert.Equal(EffectPackRules.MaxPaletteColors, paletteColors.Length);
        Assert.DoesNotContain("", paletteColors);

        Assert.Equal("bad-effect", normalized[1].Id);
        Assert.Equal("breathing", normalized[1].EffectId);
        Assert.False(normalized[1].Enabled);
        Assert.Equal("2", normalized[1].Params!["speed"]);

        var global = new GlobalLightingState { SystemRules = rules };
        LightingStateNormalizer.NormalizeGlobal(global);
        Assert.Equal(2, global.SystemRules.Count);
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
                            Metric = SystemRuleOptions.MetricCpu,
                            Operator = SystemRuleOptions.OperatorGte,
                            Threshold = 70,
                            DurationSeconds = 2,
                            EffectId = "breathing",
                            Params = new Dictionary<string, string> { ["speed"] = "1.5" },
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
            Assert.Single(read.Global.SystemRules);
            Assert.Equal("cpu-high", read.Global.SystemRules[0].Id);
            Assert.Equal(SystemRuleOptions.MetricCpu, read.Global.SystemRules[0].Metric);
            Assert.Equal(70, read.Global.SystemRules[0].Threshold);
            Assert.Equal("1.5", read.Global.SystemRules[0].Params!["speed"]);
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
        var metrics = new FakeMetricSource();
        await using var runtime = CreateRuntime(CreateDocument(device, layout, null), metrics);
        runtime.Start();
        runtime.HandleGlobalHotkey(HotkeyAction.PeekSystemRule);
        Assert.Equal(ActiveLightSource.Base, runtime.CurrentLightSource);
        await Task.Delay(1300);
        Assert.Equal(0, metrics.Reads);
        await runtime.StopAsync();
    }

    [Fact]
    public async Task Runtime_ThresholdRuleOverridesBaseAndReleases()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        var metrics = new FakeMetricSource { Battery = 10 };
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "low-battery",
                Enabled = true,
                Metric = SystemRuleOptions.MetricBattery,
                Operator = SystemRuleOptions.OperatorLt,
                Threshold = 20,
                DurationSeconds = 0,
                EffectId = "breathing",
            },
        };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, rules), metrics);
        runtime.Start();
        Assert.True(await WaitUntil(() => runtime.CurrentLightSource == ActiveLightSource.ThresholdRule, 2000));
        Assert.True(metrics.Reads > 0);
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
    public async Task Runtime_TimedPeekExpiresAndManualSwitchInterruptsOverride()
    {
        var layout = TestLayouts.Generic();
        var device = new FakeLightingDevice();
        var metrics = new FakeMetricSource { Battery = 80 };
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "low-battery",
                Enabled = true,
                Metric = SystemRuleOptions.MetricBattery,
                Operator = SystemRuleOptions.OperatorLt,
                Threshold = 20,
                DurationSeconds = 0,
                EffectId = "breathing",
            },
        };
        var hotkeys = new HotkeyConfig { Enabled = true, SystemPeekSeconds = 1, Bindings = [], GlobalBindings = [] };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, rules), metrics, hotkeys);
        runtime.Start();
        Assert.True(await WaitUntil(() => metrics.Reads > 0, 2000));

        runtime.HandleGlobalHotkey(HotkeyAction.PeekSystemRule);
        Assert.Equal(ActiveLightSource.HotkeyPeek, runtime.CurrentLightSource);
        Assert.Equal("breathing", runtime.GetStateSnapshot().Layers[0].Effect);
        Assert.True(await WaitUntil(() => runtime.CurrentLightSource == ActiveLightSource.Base, 2500));

        // 持续切换态下，手动切换设备灯效立即收回控制权。
        runtime.HandleGlobalHotkey(HotkeyAction.ToggleSystemRule);
        Assert.Equal(ActiveLightSource.HotkeyToggle, runtime.CurrentLightSource);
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
        var metrics = new FakeMetricSource { Battery = 10 };
        var rules = new List<SystemRule>
        {
            new()
            {
                Id = "low-battery",
                Enabled = true,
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
                Metric = SystemRuleOptions.MetricCpu,
                Operator = SystemRuleOptions.OperatorGte,
                Threshold = 90,
                DurationSeconds = 0,
                EffectId = "breathing",
            },
        };
        await using var runtime = CreateRuntime(CreateDocument(device, layout, rules), metrics);
        runtime.Start();
        Assert.True(await WaitUntil(() => runtime.CurrentLightSource == ActiveLightSource.ThresholdRule, 2000));
        runtime.HandleGlobalHotkey(HotkeyAction.ToggleSystemRule);
        Assert.Equal(ActiveLightSource.HotkeyToggle, runtime.CurrentLightSource);
        Assert.Equal("static-solid", runtime.CurrentSystemTarget!.EffectId);
        runtime.HandleGlobalHotkey(HotkeyAction.ToggleSystemRule);
        Assert.Equal(ActiveLightSource.ThresholdRule, runtime.CurrentLightSource);
        Assert.Equal("low-battery", runtime.CurrentSystemTarget!.RuleId);
        await runtime.StopAsync();
    }
}
