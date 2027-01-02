using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using Xunit;

namespace TopLapRgb.Tests;

public class EffectPolishTests
{
    private static void Configure(LightEffect effect, Dictionary<string, string>? parameters = null) =>
        effect.Configure(new ParamReader(effect.Schema, parameters ?? new Dictionary<string, string>()));

    // 效果帧用直通色 + Alpha 承载强度，可见亮度需按 Alpha 加权后再比较。
    private static int Level(RgbColor c) =>
        (int)MathF.Round(Math.Max(c.R, Math.Max(c.G, c.B)) * (c.A / 255f));

    private static int MaxLevel(RgbColor[] frame) =>
        frame.Aggregate(0, (m, c) => Math.Max(m, Level(c)));

    [Fact]
    public void ScanEffect_Volley_TrailFadesPastSweepEnd()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = new ScanEffect();
        Configure(effect, new Dictionary<string, string> { ["style"] = "volley", ["speed"] = "1", ["minBright"] = "0" });
        effect.AttachLayout(leds, 0);
        var frame = new RgbColor[leds.Length];
        float rate = Fx.Rate(1f, 0.8f);

        int At(double cycle)
        {
            effect.Render(frame, new EffectContext(cycle / rate, 0.016f, leds));
            return MaxLevel(frame);
        }

        int pre = At(0.775), at = At(0.780), post = At(0.785), late = At(0.995);
        Assert.True(pre > 0, $"no trail before sweep end: {pre}");
        Assert.True(at > 0, $"trail cut at sweep end: pre={pre} at={at}");
        Assert.True(at <= pre && pre - at <= 8, $"sweep-end discontinuity: pre={pre} at={at}");
        Assert.True(post > 0 && post <= at, $"rest discontinuity: at={at} post={post}");
        Assert.True(late <= 24, $"trail not faded by cycle end: {late}");
        Assert.True(Math.Abs(at - pre) <= 48, $"sweep-end discontinuity: pre={pre} at={at}");
        Assert.True(Math.Abs(post - at) <= 48, $"rest discontinuity: at={at} post={post}");
        Assert.True(late <= 24, $"trail not faded by cycle end: {late}");
    }

    [Fact]
    public void LightningEffect_BoltDecayCompletesBeforeSlotCut()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = new LightningEffect();
        Configure(effect, new Dictionary<string, string> { ["style"] = "storm", ["bolts"] = "1", ["speed"] = "1" });
        effect.AttachLayout(leds, 0);
        var frame = new RgbColor[leds.Length];
        float rate = Fx.Rate(1f, 0.55f);
        float offset = Fx.Hash(31) * 5f;

        int At(int cyc, double local)
        {
            double t = (cyc + local - offset) / rate;
            effect.Render(frame, new EffectContext(t, 0.016f, leds));
            return MaxLevel(frame);
        }

        // 阶梯闪烁是设计内的，只看槽位截止（0.36）前的余晖是否已收到零。
        int lit = At(10, 0.12);
        int tail1 = At(10, 0.34), tail2 = At(10, 0.35);
        Assert.True(lit > 60, $"bolt not visible mid-slot: {lit}");
        Assert.True(tail1 <= 12, $"bolt residual before slot cut: {tail1}");
        Assert.True(tail2 <= 12, $"bolt residual before slot cut: {tail2}");
    }

    [Fact]
    public void RainEffect_LongTrail_FadesBeforeDropReset()
    {
        var leds = TestLayouts.Generic().Leds;
        int bottomRow = leds.Max(l => l.Row);
        var effect = new RainEffect();
        Configure(effect, new Dictionary<string, string>
        {
            ["style"] = "drop", ["trail"] = "8", ["speed"] = "1", ["density"] = "0.8", ["angle"] = "0",
        });
        effect.AttachLayout(leds, 0);
        var prev = new RgbColor[leds.Length];
        var frame = new RgbColor[leds.Length];
        const float dt = 1f / 60f;
        double t = 0;
        for (int i = 0; i < 1800; i++)
        {
            effect.Render(frame, new EffectContext(t, dt, leds));
            (prev, frame) = (frame, prev);
            t += dt;
        }
        for (int i = 0; i < 900; i++)
        {
            (prev, frame) = (frame, prev);
            effect.Render(frame, new EffectContext(t, dt, leds));
            t += dt;
            for (int k = 0; k < leds.Length; k++)
            {
                if (leds[k].Row != bottomRow) continue;
                int drop = Level(prev[k]) - Level(frame[k]);
                Assert.True(drop <= 16, $"drop reset pop on bottom row at t={t:F3}: {prev[k]} -> {frame[k]}");
            }
        }
    }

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
