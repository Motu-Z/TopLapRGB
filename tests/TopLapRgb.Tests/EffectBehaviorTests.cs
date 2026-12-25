using System.Reflection;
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

    private static int PulseCount(object effect) =>
        (int)effect.GetType().GetField("_count", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(effect)!;

    private static T Configure<T>(T effect, Dictionary<string, string>? parameters = null) where T : LightEffect
    {
        effect.Configure(new ParamReader(effect.Schema, parameters ?? new Dictionary<string, string>()));
        return effect;
    }

    [Fact]
    public void RepresentativeEffects_RenderLight()
    {
        var layout = TestLayouts.Generic();

        var staticHarness = RenderHarness.Create(Single(StaticGradientEffect.EffectId), layout);
        var staticFrame = staticHarness.FrameAt(0.1);
        Assert.Contains(staticFrame, Lit);
        Assert.Equal(staticFrame, staticHarness.FrameAt(1.0));

        foreach (var effect in new[] { WaveEffect.EffectId, MarqueeEffect.EffectId })
        {
            var harness = RenderHarness.Create(Single(effect, new() { ["speed"] = "0.45" }), layout);
            bool anyLit = harness.Timeline(2.0, 20).Any(frame => frame.Any(Lit));
            Assert.True(anyLit, $"{effect} produced no light.");
        }

        var reactive = RenderHarness.Create(Single(ReactiveZoneEffect.EffectId, new() { ["mode"] = "neighbor" }), layout);
        reactive.Engine.Trigger(40, 0.0);
        var pressed = reactive.FrameAt(0.2);
        Assert.True(Lit(pressed[40]));
    }

    [Fact]
    public void RealtimeEffects_StayBlackWithoutSource_AndLightWithStub()
    {
        foreach (var effect in new[] { ScreenAmbientEffect.EffectId, AudioVizEffect.EffectId })
        {
            var without = RenderHarness.Create(Single(effect), stubs: false).Timeline(0.5, 10);
            Assert.All(without, frame => Assert.All(frame, c => Assert.True(c.R == 0 && c.G == 0 && c.B == 0)));

            var with = RenderHarness.Create(Single(effect)).Timeline(0.5, 10);
            Assert.Contains(with, frame => frame.Any(Lit));
        }
    }

    [Fact]
    public void ScreenAmbientEffect_BrightnessRangeAndBgColorFallback()
    {
        var effect = new ScreenAmbientEffect();
        Assert.DoesNotContain(effect.Schema, d => d.Key is "saturation" or "minBrightness");
        var brightnessDef = effect.Schema.Single(d => d.Key == "brightness");
        Assert.Equal(0, brightnessDef.Min, 6);
        Assert.Equal(1, brightnessDef.Max, 6);

        var leds = TestLayouts.Generic().Leds;
        var screen = new StubScreen { Color = new RgbColor(190, 210, 235, 255) };
        var zero = Configure(new ScreenAmbientEffect(), new()
        {
            ["style"] = "average", ["smoothing"] = "0", ["brightness"] = "0", ["bgColor"] = "#804020ff",
        });
        var frame = new RgbColor[leds.Length];
        zero.Render(frame, new EffectContext(0, 0, leds, null, screen));
        Assert.All(frame, c => Assert.Equal(new RgbColor(128, 64, 32, 255), c));

        var full = Configure(new ScreenAmbientEffect(), new()
        {
            ["style"] = "average", ["smoothing"] = "0", ["brightness"] = "1",
        });
        full.Render(frame, new EffectContext(0, 0, leds, null, screen));
        Assert.All(frame, c => Assert.Equal(new RgbColor(190, 210, 235, 255), c));
    }

    [Fact]
    public void ScreenAmbientEffect_FloatSmoothingConvergesBeyondByteQuantization()
    {
        var leds = TestLayouts.Generic().Leds;
        var screen = new StubScreen { Color = new RgbColor(0, 0, 0, 255) };
        var effect = Configure(new ScreenAmbientEffect(), new()
        {
            ["style"] = "average",
            ["smoothing"] = "0.95",
            ["brightness"] = "1",
            ["ignoreBlackBars"] = "true",
        });
        var frame = new RgbColor[leds.Length];
        effect.Render(frame, new EffectContext(0, 0, leds, null, screen));
        Assert.All(frame, c => Assert.Equal(0, c.R));

        screen.Color = new RgbColor(255, 255, 255, 255);
        float t = 0f;
        void Step(int count, float dt = 0.002f)
        {
            for (int i = 0; i < count; i++)
            {
                t += dt;
                effect.Render(frame, new EffectContext(t, dt, leds, null, screen));
            }
        }

        Step(1);
        Assert.InRange(frame[0].R, 1, 2);
        Step(249);
        Assert.InRange(frame[0].R, 190, 200);
        Step(350);
        Assert.InRange(frame[0].R, 240, 252);
        Step(1000, 0.005f);
        Assert.Equal(255, frame[0].R);
        Assert.Equal(255, frame[0].G);
        Assert.Equal(255, frame[0].B);
    }

    [Fact]
    public void RippleEffect_Capacity64_OriginPulseAndNoBoundsErrors()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new RippleEffect(), new()
        {
            ["shape"] = "circle",
            ["retriggerMode"] = "stack",
            ["width"] = "0.06",
            ["speed"] = "0.45",
        });
        effect.AttachLayout(leds, 1);
        var frame = new RgbColor[leds.Length];
        for (int i = 0; i < 80; i++)
        {
            var p = leds[i % leds.Length];
            effect.Trigger(p.Index, p.Zone, p.X, p.Y, 0.0);
        }
        Assert.Equal(64, PulseCount(effect));

        effect.Render(frame, new EffectContext(0.02, 0.016f, leds));
        Assert.Contains(frame, Lit);

        // 验证源键短脉冲高亮（age < 0.16s）
        effect.Reset();
        var origin = leds[leds.Length / 2];
        effect.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, 1.0);
        effect.Render(frame, new EffectContext(1.02, 0.016f, leds));
        Assert.True(Lit(frame[origin.Index]));

        // 15 FPS 第 1 帧（age = 0.066s）仍应可见
        effect.Render(frame, new EffectContext(1.066, 0.066f, leds));
        Assert.True(Lit(frame[origin.Index]));

        // 验证短 frame 缓冲不越界
        var shortFrame = new RgbColor[Math.Max(1, leds.Length / 2)];
        effect.Render(shortFrame, new EffectContext(1.05, 0.016f, leds));
    }

    [Fact]
    public void RippleEffect_InterferenceOffByDefaultAndAdditiveGlow()
    {
        Assert.DoesNotContain(new RippleEffect().Schema, d => d.Key is "wavelength" or "falloff" or "retriggerMode");
        Assert.Equal("false", new RippleEffect().Schema.Single(p => p.Key == "interference").Default);
        Assert.Equal("1.0", new RippleEffect().Schema.Single(p => p.Key == "width").Default);

        var leds = TestLayouts.Generic().Leds;
        var p0 = leds[leds.Length / 2];
        var p1 = leds[leds.Length / 4];
        var defaultParams = new Dictionary<string, string> { ["colorMode"] = "single", ["color"] = "#00e5ff" };
        var implicitOff = Configure(new RippleEffect(), defaultParams);
        implicitOff.AttachLayout(leds, 1);
        implicitOff.Trigger(p0.Index, p0.Zone, p0.X, p0.Y, 0.05);
        implicitOff.Trigger(p1.Index, p1.Zone, p1.X, p1.Y, 0.15);
        var explicitOffParams = new Dictionary<string, string>(defaultParams) { ["interference"] = "false" };
        var explicitOff = Configure(new RippleEffect(), explicitOffParams);
        explicitOff.AttachLayout(leds, 1);
        explicitOff.Trigger(p0.Index, p0.Zone, p0.X, p0.Y, 0.05);
        explicitOff.Trigger(p1.Index, p1.Zone, p1.X, p1.Y, 0.15);

        var ctx = new EffectContext(0.4, 0.016f, leds);
        var actual = new RgbColor[leds.Length];
        var explicitFrame = new RgbColor[leds.Length];
        implicitOff.Render(actual, ctx);
        explicitOff.Render(explicitFrame, ctx);
        Assert.Equal(actual, explicitFrame);

        // 复算独立正强度叠加 → 能量软饱和：同色多波纹叠加只会更亮，但不会饱和成白色。
        var expected = new RgbColor[leds.Length];
        float aspect = ctx.Aspect;
        float expand = 0.48f * aspect;
        float maxR = 0.85f * aspect;
        float width0 = 1.0f * (1f / 22f) * aspect;
        float tail0 = width0 * 1.45f;
        var energy = new float[leds.Length];
        foreach (var (x, y, row, startT, ledIdx) in new[] { (p0.X, p0.Y, p0.Row, 0.05, p0.Index), (p1.X, p1.Y, p1.Row, 0.15, p1.Index) })
        {
            double age = ctx.Time - startT;
            float radius = (float)age * expand;
            float fade = Falloff.Eval(FalloffKind.Linear, radius / maxR);
            float originBoost = age < 0.16 ? (float)(1.0 - age / 0.16) : 0f;
            for (int i = 0; i < leds.Length; i++)
            {
                float dist = Shape.EvalDistance(ShapeKind.Circle, (leds[i].X - x) * aspect, leds[i].Y - y, false);
                float inten = 0f;
                if (!float.IsPositiveInfinity(dist))
                {
                    float signed = dist - radius;
                    float norm = signed / (signed >= 0f ? width0 : tail0);
                    if (norm * norm <= 9f) inten = MathF.Exp(-norm * norm * 2.2f) * fade;
                }
                if (i == ledIdx && originBoost > inten) inten = originBoost;
                if (inten > 0.001f) energy[i] += inten;
            }
        }
        for (int i = 0; i < leds.Length; i++)
        {
            float sum = energy[i];
            byte a = sum <= 0.001f ? (byte)0 : ByteOf(255f * (1f - MathF.Exp(-sum)));
            expected[i] = a == 0 ? default : new RgbColor(0x00, 0xe5, 0xff, a);
        }
        Assert.Equal(expected, actual);

        // 光点叠加为线性光相加：两个光环交叠处只会更亮，不会被后画的光环压暗。
        var neighbor = leds.Where(l => l.Index != p0.Index).OrderBy(l => Math.Abs(l.X - p0.X) + Math.Abs(l.Y - p0.Y)).First();
        var onlyA = Configure(new RippleEffect(), new() { ["colorMode"] = "single", ["color"] = "#00e5ff" });
        var onlyB = Configure(new RippleEffect(), new() { ["colorMode"] = "single", ["color"] = "#00e5ff" });
        var both = Configure(new RippleEffect(), new() { ["colorMode"] = "single", ["color"] = "#00e5ff" });
        onlyA.AttachLayout(leds, 1); onlyB.AttachLayout(leds, 1); both.AttachLayout(leds, 1);
        onlyA.Trigger(p0.Index, p0.Zone, p0.X, p0.Y, 0.05);
        onlyB.Trigger(neighbor.Index, neighbor.Zone, neighbor.X, neighbor.Y, 0.05);
        both.Trigger(p0.Index, p0.Zone, p0.X, p0.Y, 0.05);
        both.Trigger(neighbor.Index, neighbor.Zone, neighbor.X, neighbor.Y, 0.05);
        var fa = new RgbColor[leds.Length];
        var fb = new RgbColor[leds.Length];
        var fBoth = new RgbColor[leds.Length];
        onlyA.Render(fa, ctx); onlyB.Render(fb, ctx); both.Render(fBoth, ctx);
        for (int i = 0; i < leds.Length; i++)
        {
            float sa = (float)LinearRgba.FromRgb(fa[i]).R + (float)LinearRgba.FromRgb(fa[i]).B;
            float sb = (float)LinearRgba.FromRgb(fb[i]).R + (float)LinearRgba.FromRgb(fb[i]).B;
            var lb = LinearRgba.FromRgb(fBoth[i]);
            Assert.True(lb.R + lb.B >= Math.Max(sa, sb) - 0.02f, $"overlap dimmed pixel {i}: {lb.R + lb.B:F3} < {Math.Max(sa, sb):F3}");
        }
    }

    private static byte ByteOf(float v) => v <= 0f ? (byte)0 : v >= 255f ? (byte)255 : (byte)(v + 0.5f);

    private static void GlowRef(ref RgbColor dst, RgbColor col, float inten)
    {
        inten = Math.Clamp(inten, 0f, 1f);
        var dl = LinearRgba.FromRgb(dst);
        float aOut = MathF.Min(1f, dl.A + inten);
        float inv = 1f / aOut;
        float r = MathF.Min(dl.R + LinearRgba.SrgbToLinear(col.R) * inten, aOut) * inv;
        float g = MathF.Min(dl.G + LinearRgba.SrgbToLinear(col.G) * inten, aOut) * inv;
        float b = MathF.Min(dl.B + LinearRgba.SrgbToLinear(col.B) * inten, aOut) * inv;
        dst = new RgbColor(
            ByteOf(LinearRgba.ToSrgb(r) * 255f),
            ByteOf(LinearRgba.ToSrgb(g) * 255f),
            ByteOf(LinearRgba.ToSrgb(b) * 255f),
            ByteOf(aOut * 255f));
    }

    [Fact]
    public void RippleEffect_InterferencePreservesOriginAndLinearConstructiveDestructive()
    {
        // 高密度合成采样网格，避免物理键距漏采窄波环导致相长/相消断言失真
        const int gx = 160, gy = 100;
        var leds = new LedPoint[gx * gy];
        for (int y = 0; y < gy; y++)
            for (int x = 0; x < gx; x++)
            {
                int k = y * gx + x;
                leds[k] = new LedPoint(k, $"p{k}", "p", 0.15f + 0.7f * x / (gx - 1), 0.15f + 0.7f * y / (gy - 1), 0.01f, 0.01f, 0);
            }

        Dictionary<string, string> P() => new()
        {
            ["interference"] = "true", ["colorMode"] = "single", ["color"] = "#ffffff",
            ["shape"] = "circle", ["width"] = "2.0", ["speed"] = "1.0",
        };
        int originIdx = Array.IndexOf(leds, leds.OrderBy(p => Math.Abs(p.X - 0.5f) + Math.Abs(p.Y - 0.5f)).First());
        var origin = leds[originIdx];

        var originFx = Configure(new RippleEffect(), P());
        originFx.AttachLayout(leds, 1);
        originFx.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, 0.0);
        var originFrame = new RgbColor[leds.Length];
        originFx.Render(originFrame, new EffectContext(0.05, 0.016f, leds));
        Assert.True(originFrame[origin.Index].R * (originFrame[origin.Index].A / 255f) > 120, $"origin LED too dim: {originFrame[origin.Index]}");

        var ctx = new EffectContext(0.5, 0.016f, leds);
        var single = Configure(new RippleEffect(), P());
        single.AttachLayout(leds, 1);
        single.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, 0.0);
        var singleFrame = new RgbColor[leds.Length];
        single.Render(singleFrame, ctx);
        static float Eff(RgbColor c) => c.R * (c.A / 255f);
        Assert.True(singleFrame.Max(Eff) > 100f, $"single interference pulse degenerated: maxEff={singleFrame.Max(Eff):F1}");

        var constructive = Configure(new RippleEffect(), P());
        constructive.AttachLayout(leds, 1);
        constructive.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, 0.0);
        constructive.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, 0.0);
        var conFrame = new RgbColor[leds.Length];
        constructive.Render(conFrame, ctx);

        float aspect = ctx.Aspect;
        float expand = 0.48f * aspect;
        float wavelength = 2.4f / 22f * aspect;
        float halfPeriodDelay = wavelength / (2f * expand);
        var destructive = Configure(new RippleEffect(), P());
        destructive.AttachLayout(leds, 1);
        destructive.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, 0.0);
        destructive.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, halfPeriodDelay);
        var desFrame = new RgbColor[leds.Length];
        destructive.Render(desFrame, ctx);

        int doubled = 0;
        int cancelled = 0;
        for (int i = 0; i < leds.Length; i++)
        {
            float es = Eff(singleFrame[i]), ec = Eff(conFrame[i]), ed = Eff(desFrame[i]);
            Assert.True(ec >= es - 0.5f, $"two identical pulses dimmed pixel {i}: {ec} vs {es}");
            if (es is >= 15f and <= 70f && ec >= es * 1.8f) doubled++;
            if (ec >= 100f && ed < ec / 3f) cancelled++;
        }
        Assert.True(doubled >= 50, $"expected linear constructive reinforcement on unsaturated pixels, got {doubled}");
        Assert.True(cancelled >= 50, $"expected destructive cancellation at half-period delay, got {cancelled}");
    }

    [Fact]
    public void ReactiveZoneEffect_PulseCountCapsOnRetriggersAndReturnsToZeroAfterExpiry()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new ReactiveZoneEffect(), new()
        {
            ["mode"] = "neighbor",
            ["decaySpeed"] = "1.0",
        });
        var frame = new RgbColor[leds.Length];
        for (int i = 0; i < 60; i++)
        {
            var p = leds[i % leds.Length];
            effect.Trigger(p.Index, p.Zone, p.X, p.Y, 0);
        }
        Assert.Equal(48, PulseCount(effect));
        effect.Render(frame, new EffectContext(0, 0.066f, leds));
        Assert.Equal(48, PulseCount(effect));
        Assert.Contains(frame, Lit);

        effect.Render(frame, new EffectContext(9.0, 0.066f, leds));
        Assert.Equal(0, PulseCount(effect));
        Assert.All(frame, c => Assert.Equal(new RgbColor(0, 0, 0, 0), c));
    }


    [Fact]
    public void ReactiveKeyEffect_HoldPulseExpiresAfterReleaseAndCountDropsToZero()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new ReactiveKeyEffect(), new()
        {
            
            ["holdPressed"] = "true",
            ["decaySpeed"] = "1.0",
        });
        var frame = new RgbColor[leds.Length];
        var p = leds[40];
        effect.Trigger(p.Index, p.Zone, p.X, p.Y, 0);
        effect.Render(frame, new EffectContext(6.0, 0.066f, leds));
        Assert.Equal(1, PulseCount(effect));
        effect.Release(p.Index, 6.0);
        effect.Render(frame, new EffectContext(6.5, 0.066f, leds));
        Assert.Equal(1, PulseCount(effect));
        effect.Render(frame, new EffectContext(15.0, 0.066f, leds));
        Assert.Equal(0, PulseCount(effect));

        var fast = Configure(new ReactiveKeyEffect(), new() { ["decaySpeed"] = "5.0" });
        fast.Trigger(p.Index, p.Zone, p.X, p.Y, 0);
        fast.Render(frame, new EffectContext(0.15, 0.05f, leds));
        Assert.Equal(1, PulseCount(fast));
        fast.Render(frame, new EffectContext(0.25, 0.1f, leds));
        Assert.Equal(0, PulseCount(fast));
    }


    [Fact]
    public void ReactiveKeyEffect_HoldSameKeyRetriggersKeepSingleHeldPulse()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new ReactiveKeyEffect(), new()
        {
            
            ["holdPressed"] = "true",
            ["decaySpeed"] = "1.0",
        });
        var frame = new RgbColor[leds.Length];
        var p = leds[12];
        for (int i = 0; i < 100; i++) effect.Trigger(p.Index, p.Zone, p.X, p.Y, i * 0.01);
        Assert.Equal(1, PulseCount(effect));

        effect.Render(frame, new EffectContext(1.2, 0.05f, leds));
        Assert.Equal(1, PulseCount(effect));
        var held = frame[p.Index];
        Assert.True(Lit(held));
        effect.Render(frame, new EffectContext(7.5, 0.05f, leds));
        Assert.Equal(1, PulseCount(effect));
        Assert.Equal(held, frame[p.Index]);

        effect.Release(p.Index, 7.5);
        effect.Render(frame, new EffectContext(7.6, 0.05f, leds));
        Assert.Equal(1, PulseCount(effect));
        Assert.True(Lit(frame[p.Index]));
        effect.Render(frame, new EffectContext(16.0, 0.05f, leds));
        Assert.Equal(0, PulseCount(effect));
        Assert.Equal(new RgbColor(0, 0, 0, 0), frame[p.Index]);
    }


    [Fact]
    public void ReactiveKeyEffect_HoldFullCapacityProtectsPressedKeysAndRejectsExtra()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new ReactiveKeyEffect(), new()
        {
            
            ["holdPressed"] = "true",
            ["decaySpeed"] = "1.0",
        });
        var frame = new RgbColor[leds.Length];
        for (int i = 0; i < 48; i++)
        {
            var p = leds[i];
            effect.Trigger(p.Index, p.Zone, p.X, p.Y, 0);
        }
        var extra = leds[48];
        effect.Trigger(extra.Index, extra.Zone, extra.X, extra.Y, 0.05);
        Assert.Equal(48, PulseCount(effect));
        effect.Render(frame, new EffectContext(0.1, 0.05f, leds));
        for (int i = 0; i < 48; i++) Assert.True(Lit(frame[leds[i].Index]), $"key {i} should stay lit");
        Assert.False(Lit(frame[extra.Index]));

        effect.Release(leds[0].Index, 0.2);
        effect.Trigger(extra.Index, extra.Zone, extra.X, extra.Y, 0.25);
        Assert.Equal(48, PulseCount(effect));
        effect.Render(frame, new EffectContext(0.3, 0.05f, leds));
        Assert.False(Lit(frame[leds[0].Index]));
        for (int i = 1; i < 48; i++) Assert.True(Lit(frame[leds[i].Index]), $"key {i} should stay lit");
        Assert.True(Lit(frame[extra.Index]));

        effect.ReleaseAll();
        effect.Render(frame, new EffectContext(9.0, 0.05f, leds));
        Assert.Equal(0, PulseCount(effect));
    }


    [Fact]
    public void ReactiveKeyEffect_NonHoldRapidRetriggersKeepRingOverwriteBehavior()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new ReactiveKeyEffect(), new()
        {
            
            ["holdPressed"] = "false",
            ["decaySpeed"] = "1.0",
        });
        var frame = new RgbColor[leds.Length];
        var p = leds[12];
        for (int i = 0; i < 100; i++) effect.Trigger(p.Index, p.Zone, p.X, p.Y, 0);
        Assert.Equal(48, PulseCount(effect));
        effect.Render(frame, new EffectContext(0.1, 0.05f, leds));
        Assert.True(Lit(frame[p.Index]));
        effect.Render(frame, new EffectContext(9.0, 0.05f, leds));
        Assert.Equal(0, PulseCount(effect));
        Assert.Equal(new RgbColor(0, 0, 0, 0), frame[p.Index]);
    }



    [Fact]
    public void RippleEffect_PulseCountCapsOnContinuousTriggersAndReturnsToZero()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new RippleEffect(), new()
        {
            ["shape"] = "circle",
            ["retriggerMode"] = "stack",
            ["speed"] = "0.45",
        });
        effect.AttachLayout(leds, 1);
        var frame = new RgbColor[leds.Length];
        for (int i = 0; i < 80; i++)
        {
            var p = leds[i % leds.Length];
            effect.Trigger(p.Index, p.Zone, p.X, p.Y, 0);
        }
        Assert.Equal(64, PulseCount(effect));
        effect.Render(frame, new EffectContext(0, 0.066f, leds));
        Assert.Equal(64, PulseCount(effect));
        effect.Render(frame, new EffectContext(7.0, 0.066f, leds));
        Assert.Equal(0, PulseCount(effect));
        Assert.All(frame, c => Assert.Equal(new RgbColor(0, 0, 0, 0), c));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(8, 7)]
    [InlineData(14, 12)]
    [InlineData(15, 13)]
    public void AudioVizEffect_MapsSpatialBarsThroughLogBandBoundaries(int band, int expectedBar)
    {
        var leds = TestLayouts.Generic().Leds;
        var audio = new SingleBandAudio { Band = band };
        var effect = Configure(new AudioVizEffect(), new()
        {
            ["style"] = "bars",
            ["bgColor"] = "#00000000",
            ["gain"] = "1.5",
            ["noiseFloor"] = "0.05",
        });
        var frame = new RgbColor[leds.Length];
        effect.Render(frame, new EffectContext(0, 0, leds, audio));
        var lit = new List<int>();
        for (int i = 0; i < leds.Length; i++)
            if (frame[i].A != 0) lit.Add(i);
        Assert.NotEmpty(lit);
        var bars = new HashSet<int>();
        foreach (int i in lit) bars.Add(Math.Clamp((int)(leds[i].X * 14), 0, 13));
        Assert.Contains(expectedBar, bars);
        Assert.All(bars, b => Assert.InRange(Math.Abs(b - expectedBar), 0, 1));
    }

    [Fact]
    public void StaticSplitEffects_ExposeCapabilitiesAndCustomPaintReceivesKeyColors()
    {
        var solid = new StaticSolidEffect();
        Assert.True(solid.IsStatic);
        Assert.False(solid.SupportsKeyColors);
        var paint = new CustomPaintEffect();
        Assert.True(paint.IsStatic);
        Assert.True(paint.SupportsKeyColors);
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
                    Effect = CustomPaintEffect.EffectId,
                    KeyColors = new() { [3] = "#ff0000" },
                },
            ],
        };
        var frame = RenderHarness.Create(state, TestLayouts.Generic()).FrameAt(0.1);
        Assert.Equal(new RgbColor(255, 0, 0, 255), frame[3]);
        Assert.Equal(new RgbColor(0, 0, 0, 255), frame[4]);
    }

    private sealed class SingleBandAudio : IAudioSpectrumSource
    {
        public int BandCount => 16;
        public int Band { get; init; }

        public void ReadSpectrum(Span<float> bands)
        {
            bands.Clear();
            if (Band >= 0 && Band < bands.Length) bands[Band] = 1f;
        }
    }

    [Fact]
    public void VortexEffect_StylesIndicesAndParameterIsolation()
    {
        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        string[] styles = ["spiral", "rings"];
        var probe = new VortexEffect();
        Assert.Equal(styles, probe.Schema.Single(d => d.Key == "style").Options);
        Assert.Equal("spiral", probe.Schema.Single(d => d.Key == "style").Default);
        Assert.Equal(["spiral"], probe.Schema.Single(d => d.Key == "arms").VisibleWhen!.Values);
        Assert.Equal(["spiral"], probe.Schema.Single(d => d.Key == "bladeWidth").VisibleWhen!.Values);
        Assert.Equal(["spiral"], probe.Schema.Single(d => d.Key == "twist").VisibleWhen!.Values);

        RgbColor[] RenderVortex(string style, Dictionary<string, string>? extra = null)
        {
            var p = new Dictionary<string, string> { ["style"] = style, ["colorMode"] = "single", ["color"] = "#ffffff", ["speed"] = "1.0" };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            var fx = Configure(new VortexEffect(), p);
            fx.AttachLayout(leds, 1);
            var frame = new RgbColor[leds.Length];
            fx.Render(frame, new EffectContext(1.23, 1f / 15f, leds, null, null, null, layout.AspectRatio));
            return frame;
        }

        var rendered = styles.Select(s => RenderVortex(s)).ToArray();
        for (int i = 0; i < styles.Length; i++)
            for (int j = i + 1; j < styles.Length; j++)
                Assert.NotEqual(rendered[i], rendered[j]);

        Assert.NotEqual(RenderVortex("spiral", new() { ["twist"] = "0.2" }), RenderVortex("spiral", new() { ["twist"] = "1.5" }));
        Assert.NotEqual(RenderVortex("spiral", new() { ["arms"] = "1" }), RenderVortex("spiral", new() { ["arms"] = "4" }));
        Assert.NotEqual(RenderVortex("spiral", new() { ["bladeWidth"] = "0.1" }), RenderVortex("spiral", new() { ["bladeWidth"] = "0.9" }));
        Assert.Equal(
            RenderVortex("rings", new() { ["twist"] = "0.1", ["arms"] = "1" }),
            RenderVortex("rings", new() { ["twist"] = "2.0", ["arms"] = "4" }));

        var rings = RenderVortex("rings", new() { ["colorMode"] = "multi", ["palette"] = "#ff0000,#00ff00,#0000ff" });
        Assert.True(rings.Select(c => (c.R, c.G, c.B)).Distinct().Count() >= 2, "rings multi must color each ring separately");
        Assert.True(rings.Max(c => c.R) - rings.Min(c => c.R) > 80, "rings must have bright/dark ring contrast");
    }

    [Fact]
    public void RainEffect_DefaultsAngleTrailAndSplashSpread()
    {
        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        var probe = new RainEffect();
        Assert.Equal("drop", probe.Schema.Single(d => d.Key == "style").Default);
        Assert.Equal("0.5", probe.Schema.Single(d => d.Key == "density").Default);
        Assert.Equal("3.0", probe.Schema.Single(d => d.Key == "trail").Default);

        List<RgbColor[]> TimelineRain(string style, Dictionary<string, string>? extra = null)
        {
            var p = new Dictionary<string, string> { ["style"] = style, ["density"] = "0.8", ["speed"] = "1.0" };
            if (extra != null) foreach (var kv in extra) p[kv.Key] = kv.Value;
            var fx = Configure(new RainEffect(), p);
            fx.AttachLayout(leds, 1);
            var frames = new List<RgbColor[]>();
            double t = 0;
            for (int f = 0; f < 120; f++)
            {
                t += 1.0 / 30.0;
                var frame = new RgbColor[leds.Length];
                fx.Render(frame, new EffectContext(t, 1f / 30f, leds, null, null, null, layout.AspectRatio));
                frames.Add(frame);
            }
            return frames;
        }

        foreach (string style in new[] { "drop", "splash" })
        {
            var a = TimelineRain(style, new() { ["angle"] = "0" });
            var b = TimelineRain(style, new() { ["angle"] = "25" });
            Assert.True(a.Zip(b).Any(pair => !pair.First.SequenceEqual(pair.Second)), $"{style} ignores angle");
        }
        var t1 = TimelineRain("drop", new() { ["trail"] = "1.0" });
        var t6 = TimelineRain("drop", new() { ["trail"] = "6.0" });
        Assert.True(t1.Zip(t6).Any(pair => !pair.First.SequenceEqual(pair.Second)), "trail 1.0 and 6.0 identical");

        // splash：底行存在被邻列水花点亮（而非本列下落雨滴点亮）的键位
        var splash = Configure(new RainEffect(), new() { ["style"] = "splash", ["density"] = "0.6", ["trail"] = "2.0" });
        splash.AttachLayout(leds, 1);
        var dropRows = (float[])typeof(RainEffect).GetField("_dropRow", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(splash)!;
        var keyCols = (int[])typeof(RainEffect).GetField("_keyCol", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(splash)!;
        int rows = leds.Max(l => l.Row) + 1;
        int maxRow = rows - 1;
        bool sawLateralSplash = false;
        double st = 0;
        var buf = new RgbColor[leds.Length];
        for (int f = 0; f < 1200 && !sawLateralSplash; f++)
        {
            st += 1.0 / 30.0;
            splash.Render(buf, new EffectContext(st, 1f / 30f, leds, null, null, null, layout.AspectRatio));
            for (int i = 0; i < leds.Length; i++)
            {
                if (leds[i].Row != maxRow || !Lit(buf[i])) continue;
                float ownD = dropRows[keyCols[i]] - maxRow;
                bool ownDropLit = ownD >= 0f && ownD < 2.0f;
                if (!ownDropLit) { sawLateralSplash = true; break; }
            }
        }
        Assert.True(sawLateralSplash, "splash never lit bottom-row keys from neighboring column splashes");
    }

    [Fact]
    public void FireEffect_RisesFromBottomAndBlendsBgColor()
    {
        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        Assert.Contains(new FireEffect().Schema, d => d.Key == "speed" && d.Default == "1.0");
        Assert.Contains(new FireEffect().Schema, d => d.Key == "sparks" && d.Default == "0.5");

        RgbColor[] RenderFire(Dictionary<string, string> p, double time)
        {
            var fx = Configure(new FireEffect(), p);
            fx.AttachLayout(leds, 1);
            var frame = new RgbColor[leds.Length];
            fx.Render(frame, new EffectContext(time, 1f / 15f, leds, null, null, null, layout.AspectRatio));
            return frame;
        }

        // rising：底部（Y=1）平均亮度高于顶部（Y=0）
        var baseP = new Dictionary<string, string> { ["style"] = "rising", ["sparks"] = "0" };
        for (int s = 0; s < 5; s++)
        {
            var f = RenderFire(baseP, 0.5 + s * 0.37);
            double top = 0, bottom = 0;
            int topN = 0, botN = 0;
            foreach (var l in leds)
            {
                if (l.Y < 0.15f) { top += f[l.Index].R; topN++; }
                else if (l.Y > 0.85f) { bottom += f[l.Index].R; botN++; }
            }
            Assert.True(bottom / botN > top / topN, $"fire upside down: bottom {bottom / botN} <= top {top / topN}");
        }

        var redBg = RenderFire(new() { ["style"] = "rising", ["bgColor"] = "#ff0000" }, 1.2);
        var blueBg = RenderFire(new() { ["style"] = "rising", ["bgColor"] = "#0000ff" }, 1.2);
        Assert.NotEqual(redBg, blueBg);
    }

    [Fact]
    public void AudioViz_GainAttackReleaseAreEffective()
    {
        var leds = TestLayouts.Generic().Leds;
        Dictionary<string, string> P(string gain, string attack, string release) => new()
        {
            ["style"] = "bars", ["colorMode"] = "single", ["color"] = "#ffffff",
            ["bgColor"] = "#00000000", ["noiseFloor"] = "0", ["speed"] = "1.0",
            ["gain"] = gain, ["attack"] = attack, ["release"] = release,
        };
        float RenderAudio(Dictionary<string, string> p, int frames, float level)
        {
            var fx = Configure(new AudioVizEffect(), p);
            fx.AttachLayout(leds, 1);
            var buf = new RgbColor[leds.Length];
            var audio = new FlatAudio(level);
            for (int k = 0; k < frames; k++)
                fx.Render(buf, new EffectContext(k * 0.05, 0.05f, leds, audio));
            return (float)buf.Average(c => c.A);
        }
        Assert.True(RenderAudio(P("2.0", "0.05", "0.4"), 30, 0.6f) > RenderAudio(P("0.5", "0.05", "0.4"), 30, 0.6f) + 10,
            "audio gain is not effective");
        Assert.True(RenderAudio(P("1.0", "0.05", "0.4"), 2, 0.8f) > RenderAudio(P("1.0", "1.0", "0.4"), 2, 0.8f) + 5,
            "audio attack is not effective");

        float AfterRelease(string release)
        {
            var p = P("1.0", "0.05", release);
            var fx = Configure(new AudioVizEffect(), p);
            fx.AttachLayout(leds, 1);
            var buf = new RgbColor[leds.Length];
            var on = new FlatAudio(0.8f);
            for (int k = 0; k < 40; k++)
                fx.Render(buf, new EffectContext(k * 0.05, 0.05f, leds, on));
            fx.Render(buf, new EffectContext(2.0, 0.05f, leds, new FlatAudio(0f)));
            return (float)buf.Average(c => c.A);
        }
        Assert.True(AfterRelease("2.0") > AfterRelease("0.1") + 10, "audio release is not effective");
    }

    [Fact]
    public void ReactiveZone_SpreadBrightRaisesNeighborVisibility()
    {
        var leds = TestLayouts.Generic().Leds;
        var p = leds[leds.Length / 2];
        float Render(float spreadBright)
        {
            var fx = Configure(new ReactiveZoneEffect(), new()
            {
                ["mode"] = "neighbor", ["colorMode"] = "single", ["color"] = "#ffffff",
                ["decaySpeed"] = "1.0", ["spreadBright"] = spreadBright <= 0f ? "0" : "1",
            });
            fx.AttachLayout(leds, 1);
            fx.Trigger(p.Index, p.Zone, p.X, p.Y, 0);
            var buf = new RgbColor[leds.Length];
            fx.Render(buf, new EffectContext(0.3, 0.05f, leds));
            return (float)buf.Average(c => c.A);
        }
        Assert.True(Render(1f) > Render(0f) * 1.15f, "reactive-zone spreadBright not effective");
    }

    [Fact]
    public void ScreenAmbient_EdgeConsumesIgnoreBlackBars()
    {
        var leds = TestLayouts.Generic().Leds;
        // 构造边缘黑像素 + 内部亮像素混合的网格
        var screen = new GridScreen { Cols = 8, RowCount = 5 };
        for (int r = 0; r < 5; r++)
            for (int c = 0; c < 8; c++)
                screen.Grid[r * 8 + c] = (r is 0 or 4 || c is 0 or 7) ? new RgbColor(0, 0, 0, 255) : new RgbColor(220, 160, 90, 255);

        RgbColor[] RenderEdge(bool ignore)
        {
            var fx = Configure(new ScreenAmbientEffect(), new()
            {
                ["style"] = "edge", ["ignoreBlackBars"] = ignore ? "true" : "false",
                ["smoothing"] = "0", ["brightness"] = "1",
            });
            fx.AttachLayout(leds, 1);
            var frame = new RgbColor[leds.Length];
            fx.Render(frame, new EffectContext(0, 0, leds, null, screen));
            return frame;
        }
        var on = RenderEdge(true);
        var off = RenderEdge(false);
        Assert.True(on.Sum(c => (int)c.R) > off.Sum(c => (int)c.R), $"edge ignoreBlackBars did not raise edge brightness: {on.Sum(c => (int)c.R)} vs {off.Sum(c => (int)c.R)}");
    }

    private sealed class GridScreen : IScreenSampleSource
    {
        public int Cols { get; init; }
        public int RowCount { get; init; }
        public int Columns => Cols;
        public int Rows => RowCount;
        public RgbColor[] Grid { get; } = new RgbColor[64];
        public void Sample(Span<RgbColor> grid) => Grid.AsSpan(0, Cols * Rows).CopyTo(grid);
    }

    private sealed class FlatAudio(float level) : IAudioSpectrumSource
    {
        public int BandCount => 16;
        public void ReadSpectrum(Span<float> bands) => bands.Fill(level);
    }

    [Fact]
    public void Beam_WidthAndVerticalTrailRenderContinuousStreak()
    {
        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        var p = leds[leds.Length / 2];
        RgbColor[] RenderRow(string width, double time)
        {
            var fx = Configure(new BeamEffect(), new() { ["style"] = "row", ["width"] = width, ["trail"] = "3.0" });
            fx.AttachLayout(leds, 1);
            fx.Trigger(p.Index, p.Zone, p.X, p.Y, 0);
            var frame = new RgbColor[leds.Length];
            fx.Render(frame, new EffectContext(time, 0.016f, leds, null, null, null, layout.AspectRatio));
            return frame;
        }
        int narrow = 0, narrowOffRow = 0, wide = 0, wideOffRow = 0;
        for (double t = 0.06; t <= 0.5; t += 0.06)
        {
            var nf = RenderRow("0.5", t);
            var wf = RenderRow("4.0", t);
            int nLit = nf.Count(c => c.A > 20);
            if (nLit <= narrow) continue;
            narrow = nLit;
            narrowOffRow = leds.Where((l, i) => l.Row != p.Row && nf[i].A > 20).Count();
            wide = wf.Count(c => c.A > 20);
            wideOffRow = leds.Where((l, i) => l.Row != p.Row && wf[i].A > 20).Count();
        }
        Assert.True(narrow >= 3 && narrowOffRow == 0, $"narrow row beam broken or leaked: lit={narrow}, offRow={narrowOffRow}");
        Assert.True(wide > narrow && wideOffRow > 0, $"beam width slider ineffective: narrow={narrow}, wide={wide}, wideOffRow={wideOffRow}");

        var colFx = Configure(new BeamEffect(), new() { ["style"] = "col", ["width"] = "1.0", ["trail"] = "4.0" });
        colFx.AttachLayout(leds, 1);
        colFx.Trigger(p.Index, p.Zone, p.X, p.Y, 0);
        var colFrame = new RgbColor[leds.Length];
        colFx.Render(colFrame, new EffectContext(0.12, 0.016f, leds, null, null, null, layout.AspectRatio));
        var litYs = leds.Where((l, i) => colFrame[i].A > 25).Select(l => l.Y).ToList();
        Assert.True(litYs.Count >= 4, $"col beam not continuous: lit={litYs.Count}");
        Assert.True(litYs.Max() - litYs.Min() > 0.3f, $"col beam trail too short: span={litYs.Max() - litYs.Min():F3}");
    }

    [Fact]
    public void SpreadAudioLightningAndWaveBarFixesHold()
    {
        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        RgbColor[] RenderSimple(string id, Dictionary<string, string> p, double t = 0.5, IAudioSpectrumSource? audio = null)
        {
            var fx = EffectCatalog.CreateAll().Single(e => e.Id == id);
            Configure(fx, p);
            fx.AttachLayout(leds, 1);
            var frame = new RgbColor[leds.Length];
            fx.Render(frame, new EffectContext(t, 0.033f, leds, audio, null, null, layout.AspectRatio));
            return frame;
        }
        static int DiffCount(RgbColor[] a, RgbColor[] b) => a.Zip(b).Count(p => !p.First.Equals(p.Second));

        var rotBase = RenderSimple("rainbow", new() { ["style"] = "rotate", ["spread"] = "0" });
        foreach (string s in new[] { "0.2", "0.4", "0.6", "0.8" })
        {
            var rot = RenderSimple("rainbow", new() { ["style"] = "rotate", ["spread"] = s });
            Assert.True(DiffCount(rotBase, rot) > 20, $"rainbow rotate spread={s} stuck in dead zone");
        }

        double GradDiff(string a, string b)
        {
            var fa = RenderSimple("static-gradient", new() { ["spread"] = a });
            var fb = RenderSimple("static-gradient", new() { ["spread"] = b });
            return fa.Zip(fb).Average(p => Math.Abs(p.First.R - p.Second.R) + Math.Abs(p.First.G - p.Second.G) + Math.Abs(p.First.B - p.Second.B));
        }
        double d0 = GradDiff("0", "0.05"), d1 = GradDiff("0.05", "0.10");
        Assert.True(d0 > 1.0 && d1 / d0 < 1.8 && d1 / d0 > 0.55, $"gradient spread jump near 0: d0={d0:F2}, d1={d1:F2}");

        // wave 已删除；音频律动 beat 在低频突增时闪烁、静音后回落。
        var beatFx = Configure(new AudioVizEffect(), new() { ["style"] = "beat", ["bgColor"] = "#00000000", ["colorMode"] = "multi", ["palette"] = "#ff0000,#00ff00,#0000ff" });
        beatFx.AttachLayout(leds, 1);
        var audio = new StubAudio { Level = 0.15f };
        var wf = new RgbColor[leds.Length];
        for (int k = 0; k < 10; k++) beatFx.Render(wf, new EffectContext(k * 0.05, 0.05f, leds, audio));
        audio.Level = 0.95f;
        for (int k = 10; k < 14; k++) beatFx.Render(wf, new EffectContext(k * 0.05, 0.05f, leds, audio));
        Assert.True(wf.Count(c => c.A > 128) > leds.Length / 3, "audio beat did not flash on low-frequency transient");
        audio.Level = 0f;
        for (int k = 14; k < 80; k++) beatFx.Render(wf, new EffectContext(k * 0.05, 0.05f, leds, audio));
        Assert.All(wf, c => Assert.Equal(0, c.A));

        var barsFx = Configure(new AudioVizEffect(), new() { ["style"] = "bars", ["gain"] = "1.0", ["noiseFloor"] = "0.05" });
        barsFx.AttachLayout(leds, 1);
        var flat = new FlatAudio(0.7f);
        for (int k = 0; k < 15; k++) barsFx.Render(wf, new EffectContext(k * 0.05, 0.05f, leds, flat));
        double fullRatio = wf.Count(c => c.A >= 250) / (double)wf.Length;
        Assert.True(fullRatio < 0.75, $"audio bars saturate too early at 0.7: full={fullRatio:P1}");

        var storm4 = Configure(new LightningEffect(), new() { ["style"] = "storm", ["bolts"] = "4", ["skyFlash"] = "0" });
        var storm1Ref = Configure(new LightningEffect(), new() { ["style"] = "storm", ["bolts"] = "1", ["skyFlash"] = "0" });
        var lf4 = new RgbColor[leds.Length];
        var lfRef1 = new RgbColor[leds.Length];
        var lfAfter = new RgbColor[leds.Length];
        bool foundActive = false;
        for (int k = 1; k <= 600; k++)
        {
            double t = k * 0.02;
            storm4.Render(lf4, new EffectContext(t, 0.02f, leds, null, null, null, layout.AspectRatio));
            storm1Ref.Render(lfRef1, new EffectContext(t, 0.02f, leds, null, null, null, layout.AspectRatio));
            if (DiffCount(lf4, lfRef1) >= 3 && lf4.Sum(c => (int)c.A) > 500)
            {
                Configure(storm4, new() { ["style"] = "storm", ["bolts"] = "1", ["skyFlash"] = "0" });
                storm4.Render(lfAfter, new EffectContext(t, 0.02f, leds, null, null, null, layout.AspectRatio));
                Assert.Equal(lf4, lfAfter);
                foundActive = true;
                break;
            }
        }
        Assert.True(foundActive, "no active extra-slot bolt found to verify non-cut latch");

        var waveBars = RenderSimple("wave", new() { ["style"] = "bars", ["direction"] = "0", ["minBright"] = "0" }, 0.3);
        double topAvg = leds.Where(l => l.Row == 0).Average(l => (int)waveBars[l.Index].A);
        double botAvg = leds.Where(l => l.Row == leds.Max(x => x.Row)).Average(l => (int)waveBars[l.Index].A);
        Assert.True(botAvg > topAvg, $"wave bars hang from top: bottom={botAvg:F0}, top={topAvg:F0}");
    }

    [Fact]
    public void AllEffects_RenderHotPathAllocatesZeroBytesAfterAttach()
    {
        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        var audio = new StubAudio();
        var screen = new StubScreen();
        var telemetry = new StubTelemetry();
        int layoutKey = layout.Id.GetHashCode(StringComparison.Ordinal);

        foreach (var fx in EffectCatalog.CreateAll())
        {
            var p = new Dictionary<string, string>();
            foreach (var d in fx.Schema) p[d.Key] = d.Default;
            if (fx.Id == "ripple") p["interference"] = "true";
            if (fx.Id == "rain") p["density"] = "0.8";
            if (fx.Id == "marquee") p["style"] = "border";
            fx.Configure(new ParamReader(fx.Schema, p));
            fx.AttachLayout(leds, layoutKey);
            fx.SetKeyColors(new Dictionary<int, string> { [1] = "#ff0000", [2] = "#00ff00" });
            var frame = new RgbColor[leds.Length];

            for (int k = 0; k < 12; k++)
            {
                double tk = k * (1.0 / 15.0);
                fx.Trigger(k % leds.Length, leds[k % leds.Length].Zone, leds[k % leds.Length].X, leds[k % leds.Length].Y, tk);
                fx.Render(frame, new EffectContext(tk, 1f / 15f, leds, audio, screen, telemetry, layout.AspectRatio));
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int k = 0; k < 100; k++)
            {
                double tk = 1.0 + k * (1.0 / 15.0);
                fx.Render(frame, new EffectContext(tk, 1f / 15f, leds, audio, screen, telemetry, layout.AspectRatio));
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated == 0, $"{fx.Id} Render allocated {allocated} bytes over 100 frames");
        }
    }

    [Fact]
    public void ScanVolley_FanBurstCoversRowsColumnsAndBeamCount()
    {
        var schema = new ScanEffect().Schema;
        Assert.Equal(["oneway", "bounce", "collide", "volley"], schema.Single(d => d.Key == "style").Options!);
        var beamsDef = schema.Single(d => d.Key == "beams");
        Assert.Equal(["volley"], beamsDef.VisibleWhen!.Values!);
        Assert.Equal("7", beamsDef.Default);

        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        var fx = Configure(new ScanEffect(), new() { ["style"] = "volley", ["speed"] = "1.0", ["width"] = "2.0" });
        fx.AttachLayout(leds, 1);
        var buf = new RgbColor[leds.Length];
        var litRows = new HashSet<int>();
        var litCols = new HashSet<int>();
        bool sawDark = false;
        for (int k = 0; k < 180; k++)
        {
            double t = k / 30.0;
            fx.Render(buf, new EffectContext(t, 1f / 30f, leds, null, null, null, layout.AspectRatio));
            int lit = 0;
            for (int i = 0; i < leds.Length; i++)
            {
                if (buf[i].A <= 20) continue;
                lit++;
                litRows.Add(leds[i].Row);
                litCols.Add(leds[i].Col);
            }
            if (k > 5 && lit == 0) sawDark = true;
        }
        Assert.True(litRows.Count >= 4, $"volley fan never spread across rows: {litRows.Count}");
        Assert.True(litCols.Count >= 12, $"volley fan never swept across columns: {litCols.Count}");
        Assert.True(sawDark, "volley has no dark gap between salvos");

        var few = Configure(new ScanEffect(), new() { ["style"] = "volley", ["beams"] = "3", ["speed"] = "1.0" });
        var many = Configure(new ScanEffect(), new() { ["style"] = "volley", ["beams"] = "9", ["speed"] = "1.0" });
        few.AttachLayout(leds, 1);
        many.AttachLayout(leds, 1);
        var fa = new RgbColor[leds.Length];
        var fb = new RgbColor[leds.Length];
        bool differs = false;
        for (int k = 0; k < 30 && !differs; k++)
        {
            double t = 0.25 + k / 30.0;
            few.Render(fa, new EffectContext(t, 1f / 30f, leds, null, null, null, layout.AspectRatio));
            many.Render(fb, new EffectContext(t, 1f / 30f, leds, null, null, null, layout.AspectRatio));
            differs = !fa.SequenceEqual(fb);
        }
        Assert.True(differs, "beam count slider does not change volley render");
    }

    [Fact]
    public void FlowMatrix_StylesMirrorReferenceEffect()
    {
        var schema = new FlowEffect().Schema;
        Assert.Equal(["cloud", "drift", "matrix"], schema.Single(d => d.Key == "style").Options!);
        var styleDef = schema.Single(d => d.Key == "matrixStyle");
        Assert.Equal(["diagonal", "column", "laser", "diffuse"], styleDef.Options!);
        Assert.Equal("diagonal", styleDef.Default);
        Assert.Equal(["matrix"], styleDef.VisibleWhen!.Values!);
        var densityDef = schema.Single(d => d.Key == "matrixDensity");
        Assert.Equal("2", densityDef.Default);
        Assert.Equal(1.0, densityDef.Min);
        Assert.Equal(5.0, densityDef.Max);
        Assert.Equal(["matrix"], densityDef.VisibleWhen!.Values!);

        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        foreach (string ms in new[] { "diagonal", "column", "laser", "diffuse" })
        {
            var fx = Configure(new FlowEffect(), new() { ["style"] = "matrix", ["matrixStyle"] = ms, ["speed"] = "1.0", ["matrixDensity"] = "3" });
            fx.AttachLayout(leds, 1);
            var buf = new RgbColor[leds.Length];
            var first = new RgbColor[leds.Length];
            bool hasFirst = false, animates = false;
            int lit = 0;
            for (int k = 0; k < 150; k++)
            {
                fx.Render(buf, new EffectContext(k / 30.0, 1f / 30f, leds, null, null, null, layout.AspectRatio));
                for (int i = 0; i < buf.Length; i++) if (buf[i].A > 20) lit++;
                if (!hasFirst)
                {
                    buf.AsSpan().CopyTo(first);
                    hasFirst = true;
                }
                else if (!buf.SequenceEqual(first))
                {
                    animates = true;
                }
            }
            Assert.True(lit > 60, $"matrix style {ms} barely lights keys: {lit}");
            Assert.True(animates, $"matrix style {ms} is static");
        }
    }

    [Fact]
    public void FlowMatrix_ColumnFallsWithFadingTrail()
    {
        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        var fx = Configure(new FlowEffect(), new() { ["style"] = "matrix", ["matrixStyle"] = "column", ["speed"] = "1.0", ["matrixDensity"] = "3" });
        fx.AttachLayout(leds, 1);
        var buf = new RgbColor[leds.Length];
        bool sawTrail = false;
        float widthUnits = layout.AspectRatio * Math.Max(1, leds[0].Rows);
        for (int k = 0; k < 180 && !sawTrail; k++)
        {
            fx.Render(buf, new EffectContext(k / 30.0, 1f / 30f, leds, null, null, null, layout.AspectRatio));
            var cols = new Dictionary<int, List<(int Row, RgbColor C)>>();
            for (int i = 0; i < leds.Length; i++)
            {
                if (buf[i].A <= 10) continue;
                int col = Math.Clamp((int)(leds[i].X * widthUnits + 0.5), 0, 23);
                if (!cols.TryGetValue(col, out var list)) cols[col] = list = new List<(int Row, RgbColor C)>();
                list.Add((leds[i].Row, buf[i]));
            }
            foreach (var lit in cols.Values)
            {
                if (lit.Count < 3) continue;
                lit.Sort((a, b) => a.Row.CompareTo(b.Row));
                var head = lit[0].C;
                bool sameColor = lit.All(x => x.C.R == head.R && x.C.G == head.G && x.C.B == head.B);
                bool rises = true;
                for (int j = 1; j < lit.Count; j++) if (lit[j].C.A < lit[j - 1].C.A) { rises = false; break; }
                if (sameColor && rises && lit[^1].C.A - lit[0].C.A > 40)
                {
                    sawTrail = true;
                    break;
                }
            }
        }
        Assert.True(sawTrail, "column matrix never rendered a falling head with fading trail");
    }
}
