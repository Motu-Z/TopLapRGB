using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using Xunit;

namespace TopLapRgb.Tests;

public class EffectPolishTests
{
    private static void Configure(LightEffect effect, Dictionary<string, string>? parameters = null) =>
        effect.Configure(new ParamReader(effect.Schema, parameters ?? new Dictionary<string, string>()));

    [Fact]
    public void WaveEffect_DirectionChange_RecomputesWithoutReattach()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = new WaveEffect();
        var parameters = new Dictionary<string, string> { ["style"] = "linear", ["speed"] = "0.35" };
        Configure(effect, parameters);
        effect.AttachLayout(leds, 0);
        var first = new RgbColor[leds.Length];
        effect.Render(first, new EffectContext(0.7, 0.05f, leds));

        parameters["direction"] = "90";
        Configure(effect, parameters);
        var moved = new RgbColor[leds.Length];
        effect.Render(moved, new EffectContext(0.7, 0.05f, leds));
        Assert.NotEqual(first, moved);

        var fresh = new WaveEffect();
        Configure(fresh, parameters);
        fresh.AttachLayout(leds, 0);
        var expected = new RgbColor[leds.Length];
        fresh.Render(expected, new EffectContext(0.7, 0.05f, leds));
        Assert.Equal(expected, moved);
    }
}
