using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using Xunit;

namespace TopLapRgb.Tests;

public class EffectBehaviorTests
{
    private static LightingState Single(string effect, Dictionary<string, string>? parameters = null) => new()
    {
        Brightness = 1,
        Layers = [new LayerState { Id = "l1", Effect = effect, Params = parameters }],
    };

    private static bool Lit(RgbColor c) => c.R > 0 || c.G > 0 || c.B > 0;

    [Fact]
    public void RepresentativeEffects_RenderLight()
    {
        var layout = TestLayouts.Generic();

        var staticHarness = RenderHarness.Create(Single(StaticEffect.EffectId, new() { ["style"] = "线性渐变" }), layout);
        var staticFrame = staticHarness.FrameAt(0.1);
        Assert.Contains(staticFrame, Lit);
        Assert.Equal(staticFrame, staticHarness.FrameAt(1.0));

        foreach (var effect in new[] { WaveEffect.EffectId, MarqueeEffect.EffectId })
        {
            var harness = RenderHarness.Create(Single(effect, new() { ["speed"] = "5" }), layout);
            bool anyLit = harness.Timeline(2.0, 20).Any(frame => frame.Any(Lit));
            Assert.True(anyLit, $"{effect} produced no light.");
        }

        var reactive = RenderHarness.Create(Single(ReactiveEffect.EffectId, new() { ["style"] = "所属区域" }), layout);
        reactive.Engine.Trigger(40, 0.0);
        var pressed = reactive.FrameAt(0.2);
        Assert.True(Lit(pressed[40]));
    }

    [Fact]
    public void RealtimeEffects_StayBlackWithoutSource_AndLightWithStub()
    {
        foreach (var effect in new[] { ScreenAmbientEffect.EffectId, AudioVizEffect.EffectId, SysTelemetryEffect.EffectId })
        {
            var without = RenderHarness.Create(Single(effect), stubs: false).Timeline(0.5, 10);
            Assert.All(without, frame => Assert.All(frame, c => Assert.True(c.R == 0 && c.G == 0 && c.B == 0)));

            var with = RenderHarness.Create(Single(effect)).Timeline(0.5, 10);
            Assert.Contains(with, frame => frame.Any(Lit));
        }
    }
}
