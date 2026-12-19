using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using Xunit;

namespace TopLapRgb.Tests;

public class EffectRefactorTests
{
    private static bool Lit(RgbColor c) => c.R > 0 || c.G > 0 || c.B > 0;

    private static RgbColor[] Render(string effect, Dictionary<string, string>? parameters = null, double time = 1.23, Action<RenderHarness>? setup = null)
    {
        var state = new LightingState
        {
            Brightness = 1,
            Layers = [new LayerState { Id = "l1", Effect = effect, Params = parameters }],
        };
        var harness = RenderHarness.Create(state, TestLayouts.Generic());
        setup?.Invoke(harness);
        return harness.FrameAt(time);
    }

    [Fact]
    public void LegacyStateWithoutNewParams_MatchesExplicitDefaults()
    {
        var pairs = new (string Effect, Dictionary<string, string> Old, Dictionary<string, string> New)[]
        {
            ("breathing", new() { ["style"] = "奇偶交替" }, new() { ["style"] = "奇偶交替", ["waveform"] = "正弦" }),
            ("strobe", new() { ["style"] = "交替闪烁", ["dutyCycle"] = "0.35" }, new() { ["style"] = "交替闪烁", ["dutyCycle"] = "0.35", ["waveform"] = "方波" }),
            ("wave", new() { ["style"] = "双向对冲" }, new() { ["style"] = "双向对冲", ["waveform"] = "正弦" }),
            ("wave", new() { ["style"] = "柱状波浪" }, new() { ["style"] = "柱状波浪", ["waveform"] = "正弦" }),
            ("color-cycle", new() { ["style"] = "中心辐射" }, new() { ["style"] = "中心辐射", ["waveform"] = "锯齿波" }),
            ("scan", new() { ["style"] = "单向扫掠" }, new() { ["style"] = "单向扫掠", ["waveform"] = "锯齿波" }),
            ("scan", new() { ["style"] = "往返折返" }, new() { ["style"] = "往返折返", ["waveform"] = "正弦" }),
            ("scan", new() { ["style"] = "对撞聚散" }, new() { ["style"] = "对撞聚散", ["waveform"] = "正弦" }),
        };

        foreach (var (effect, oldParams, newParams) in pairs)
        {
            foreach (double t in new[] { 0.31, 1.27, 2.63 })
                Assert.Equal(Render(effect, oldParams, t), Render(effect, newParams, t));
        }
    }

    [Fact]
    public void LegacyInteractiveState_MatchesExplicitDefaults()
    {
        void Setup(RenderHarness h, int led)
        {
            h.Engine.Trigger(led, 0);
        }

        var reactiveOld = new Dictionary<string, string> { ["style"] = "邻近扩散", ["radius"] = "0.2", ["speed"] = "5" };
        var reactiveNew = new Dictionary<string, string> { ["style"] = "邻近扩散", ["radius"] = "0.2", ["speed"] = "5", ["shape"] = "圆形", ["falloff"] = "指数" };
        foreach (double t in new[] { 0.2, 0.9 })
            Assert.Equal(Render("reactive", reactiveOld, t, h => Setup(h, 40)), Render("reactive", reactiveNew, t, h => Setup(h, 40)));

        var rippleCases = new (string Style, string Shape)[]
        {
            ("圆形", "圆形"),
            ("十字", "十字"),
            ("单行扩散", "单行"),
            ("单列扩散", "单列"),
        };
        foreach (var (style, shape) in rippleCases)
        {
            var oldParams = new Dictionary<string, string> { ["style"] = style, ["speed"] = "5" };
            var newParams = new Dictionary<string, string> { ["style"] = style, ["shape"] = shape, ["falloff"] = "线性", ["speed"] = "5" };
            foreach (double t in new[] { 0.15, 0.5 })
                Assert.Equal(Render("ripple", oldParams, t, h => Setup(h, 40)), Render("ripple", newParams, t, h => Setup(h, 40)));
        }
    }

    [Fact]
    public void ReactiveHoldPulseSurvivesMoreThanCapacityOtherTriggers()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = new ReactiveEffect();
        effect.Configure(new ParamReader(effect.Schema, new Dictionary<string, string>
        {
            ["style"] = "单键消退",
            ["holdWhilePressed"] = "true",
            ["speed"] = "5",
        }));
        var frame = new RgbColor[leds.Length];
        var held = leds[12];
        effect.Trigger(held.Index, held.Zone, held.X, held.Y, 0);
        for (int i = 0; i < 60; i++)
        {
            var p = leds[(i + 20) % leds.Length];
            if (p.Index == held.Index) continue;
            effect.Trigger(p.Index, p.Zone, p.X, p.Y, 0.01 * i);
        }
        for (int i = 0; i < leds.Length; i++)
            if (i != held.Index) effect.Release(i, 1.0);
        effect.Render(frame, new EffectContext(2.0, 0.066f, leds));
        Assert.True(Lit(frame[held.Index]));
    }

    [Fact]
    public void EffectCatalog_RegisterAddsRenderableExtension()
    {
        const string id = "test-extension-dummy";
        EffectCatalog.Register(id, () => new DummyEffect());
        Assert.IsType<DummyEffect>(EffectCatalog.Create(id));

        var frame = Render(id, null, 0.1);
        Assert.All(frame, c => Assert.True(c.G > 0));

        var all = EffectCatalog.CreateAll();
        Assert.Contains(all, e => e.Id == id);
        string[] expected =
        [
            "static", "breathing", "strobe", "color-cycle", "aurora", "wave", "vortex", "marquee",
            "scan", "meteor", "rain", "sparkle", "fire", "lightning", "ripple", "reactive",
            "heatmap", "screen-ambient", "audio-viz", "sys-telemetry",
        ];
        Assert.Equal(expected, all.Take(20).Select(e => e.Id));
    }

    [Fact]
    public void StaticEffect_ExposesCapabilitiesAndReceivesKeyColors()
    {
        var effect = new StaticEffect();
        Assert.True(effect.IsStatic);
        Assert.True(effect.SupportsKeyColors);
        Assert.False(new WaveEffect().IsStatic);
        Assert.False(new WaveEffect().SupportsKeyColors);

        var state = new LightingState
        {
            Brightness = 1,
            Layers =
            [
                new LayerState
                {
                    Id = "s",
                    Effect = StaticEffect.EffectId,
                    Params = new() { ["style"] = "逐键涂色" },
                    KeyColors = new() { [3] = "#ff0000" },
                },
            ],
        };
        var frame = RenderHarness.Create(state, TestLayouts.Generic()).FrameAt(0.1);
        Assert.Equal(new RgbColor(255, 0, 0, 255), frame[3]);
    }

    private sealed class DummyEffect : LightEffect
    {
        public override string Id => "test-extension-dummy";
        public override string Name => "Dummy";
        public override IReadOnlyList<ParamDef> Schema { get; } = [];
        public override void Configure(ParamReader p) { }
        public override void Render(Span<RgbColor> frame, EffectContext ctx)
        {
            for (int i = 0; i < frame.Length; i++) frame[i] = new RgbColor(0, 255, 0, 255);
        }
    }
}
