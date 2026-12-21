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
    public void DefaultParams_MatchLegacyVisuals()
    {
        var pairs = new (string Effect, Dictionary<string, string> Old, Dictionary<string, string> New)[]
        {
            ("breathing", new() { ["style"] = "alternate" }, new() { ["style"] = "alternate", ["waveform"] = "sine" }),
            ("strobe", new() { ["style"] = "alternate", ["dutyCycle"] = "0.35" }, new() { ["style"] = "alternate", ["dutyCycle"] = "0.35", ["waveform"] = "square" }),
            ("wave", new() { ["style"] = "mirror" }, new() { ["style"] = "mirror", ["waveform"] = "sine" }),
            ("wave", new() { ["style"] = "bars" }, new() { ["style"] = "bars", ["waveform"] = "sine" }),
            ("color-cycle", new() { ["style"] = "radial" }, new() { ["style"] = "radial", ["waveform"] = "saw" }),
            ("scan", new() { ["style"] = "oneway", ["waveform"] = "sine" }, new() { ["style"] = "oneway" }),
        };

        foreach (var (effect, oldParams, newParams) in pairs)
        {
            foreach (double t in new[] { 0.31, 1.27, 2.63 })
                Assert.Equal(Render(effect, oldParams, t), Render(effect, newParams, t));
        }
    }

    [Fact]
    public void InteractiveDefaultParams_MatchLegacyVisuals()
    {
        void Setup(RenderHarness h, int led)
        {
            h.Engine.Trigger(led, 0);
        }

        var reactiveOld = new Dictionary<string, string> { ["style"] = "neighbor", ["radius"] = "0.2", ["speed"] = "0.45" };
        var reactiveNew = new Dictionary<string, string> { ["style"] = "neighbor", ["radius"] = "0.2", ["speed"] = "0.45", ["shape"] = "circle", ["falloff"] = "exp" };
        foreach (double t in new[] { 0.2, 0.9 })
            Assert.Equal(Render("reactive", reactiveOld, t, h => Setup(h, 40)), Render("reactive", reactiveNew, t, h => Setup(h, 40)));

        var rippleOld = new Dictionary<string, string> { ["speed"] = "0.45" };
        var rippleNew = new Dictionary<string, string> { ["speed"] = "0.45", ["shape"] = "circle", ["falloff"] = "linear" };
        foreach (double t in new[] { 0.15, 0.5 })
            Assert.Equal(Render("ripple", rippleOld, t, h => Setup(h, 40)), Render("ripple", rippleNew, t, h => Setup(h, 40)));
    }

    [Fact]
    public void ReactiveHoldPulseSurvivesMoreThanCapacityOtherTriggers()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = new ReactiveEffect();
        effect.Configure(new ParamReader(effect.Schema, new Dictionary<string, string>
        {
            ["style"] = "key",
            ["holdWhilePressed"] = "true",
            ["speed"] = "0.45",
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
                    Params = new() { ["style"] = "perKey" },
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
