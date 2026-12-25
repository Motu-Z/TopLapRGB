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

        var staticHarness = RenderHarness.Create(Single(StaticEffect.EffectId, new() { ["style"] = "linear" }), layout);
        var staticFrame = staticHarness.FrameAt(0.1);
        Assert.Contains(staticFrame, Lit);
        Assert.Equal(staticFrame, staticHarness.FrameAt(1.0));

        foreach (var effect in new[] { WaveEffect.EffectId, MarqueeEffect.EffectId })
        {
            var harness = RenderHarness.Create(Single(effect, new() { ["speed"] = "0.45" }), layout);
            bool anyLit = harness.Timeline(2.0, 20).Any(frame => frame.Any(Lit));
            Assert.True(anyLit, $"{effect} produced no light.");
        }

        var reactive = RenderHarness.Create(Single(ReactiveEffect.EffectId, new() { ["style"] = "zone" }), layout);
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

    [Fact]
    public void ScreenAmbientEffect_HsvSaturationBoostsLowSaturationBlue()
    {
        var leds = TestLayouts.Generic().Leds;
        var screen = new StubScreen { Color = new RgbColor(190, 210, 235, 255) };
        var effect = Configure(new ScreenAmbientEffect(), new()
        {
            ["style"] = "average",
            ["smoothing"] = "0",
            ["saturation"] = "1.5",
            ["brightness"] = "1",
            ["minBrightness"] = "0",
            ["ignoreBlackBars"] = "true",
        });
        var frame = new RgbColor[leds.Length];
        effect.Render(frame, new EffectContext(0, 0, leds, null, screen));
        var c = frame[0];
        static float Sat(RgbColor x) =>
            (MathF.Max(x.R, MathF.Max(x.G, x.B)) - MathF.Min(x.R, MathF.Min(x.G, x.B))) /
            MathF.Max(1f, MathF.Max(x.R, MathF.Max(x.G, x.B)));

        // s^(1/saturation^2) 幂律放大：saturation=1.5 时 exp≈0.444，浅蓝饱和度约 0.191→0.481。
        Assert.True(Sat(c) > Sat(screen.Color) * 2.2f,
            $"饱和度未明显提高: {Sat(screen.Color):F3} -> {Sat(c):F3}");
        Assert.True(c.R < 140, $"低通道未明显下降: {c.R} vs {screen.Color.R}");
        Assert.InRange(c.B, 233, 235); // 最高通道（明度）基本保持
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
            ["saturation"] = "1",
            ["brightness"] = "1",
            ["minBrightness"] = "0",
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
    public void RippleEffect_InterferenceOffByDefaultAndLegacyPixelsUnchanged()
    {
        var wlDef = new RippleEffect().Schema.Single(p => p.Key == "wavelength");
        Assert.NotNull(wlDef.VisibleWhen);
        Assert.Equal("interference", wlDef.VisibleWhen!.Key);
        Assert.Contains("true", wlDef.VisibleWhen.Values);
        Assert.Equal("false", new RippleEffect().Schema.Single(p => p.Key == "interference").Default);

        var leds = TestLayouts.Generic().Leds;
        var p0 = leds[leds.Length / 2];
        var p1 = leds[leds.Length / 4];
        var defaultParams = new Dictionary<string, string> { ["colorMode"] = "single", ["color"] = "#00e5ff" };
        var implicitOff = Configure(new RippleEffect(), defaultParams);
        implicitOff.Trigger(p0.Index, p0.Zone, p0.X, p0.Y, 0.05);
        implicitOff.Trigger(p1.Index, p1.Zone, p1.X, p1.Y, 0.15);
        var explicitOffParams = new Dictionary<string, string>(defaultParams) { ["interference"] = "false" };
        var explicitOff = Configure(new RippleEffect(), explicitOffParams);
        explicitOff.Trigger(p0.Index, p0.Zone, p0.X, p0.Y, 0.05);
        explicitOff.Trigger(p1.Index, p1.Zone, p1.X, p1.Y, 0.15);

        var ctx = new EffectContext(0.4, 0.016f, leds);
        var actual = new RgbColor[leds.Length];
        var explicitFrame = new RgbColor[leds.Length];
        implicitOff.Render(actual, ctx);
        explicitOff.Render(explicitFrame, ctx);
        Assert.Equal(actual, explicitFrame);

        // 独立复算原正强度独立 Glow 公式，确保未开启干涉时输出逐像素不变。
        var expected = new RgbColor[leds.Length];
        float aspect = ctx.Aspect;
        float expand = (0.12f + 0.45f * 0.75f) * aspect;
        float maxR = 0.85f * aspect;
        foreach (var (x, y, row, start, ledIdx) in new[] { (p0.X, p0.Y, p0.Row, 0.05, p0.Index), (p1.X, p1.Y, p1.Row, 0.15, p1.Index) })
        {
            double age = ctx.Time - start;
            float radius = (float)age * expand;
            float fade = Falloff.Eval(FalloffKind.Linear, radius / maxR);
            float originBoost = age < 0.16 ? (float)(1.0 - age / 0.16) : 0f;
            for (int i = 0; i < leds.Length; i++)
            {
                float dist = Shape.EvalDistance(ShapeKind.Circle, (leds[i].X - x) * aspect, leds[i].Y - y, leds[i].Row == row, 0.045f * aspect);
                float inten = 0f;
                if (!float.IsPositiveInfinity(dist))
                {
                    float signed = dist - radius;
                    float norm = signed / (signed >= 0f ? 0.10f : 0.145f);
                    if (norm * norm <= 9f) inten = MathF.Exp(-norm * norm * 2.2f) * fade;
                }
                if (i == ledIdx && originBoost > inten) inten = originBoost;
                if (inten > 0.001f) GlowRef(ref expected[i], new RgbColor(0x00, 0xe5, 0xff), inten);
            }
        }
        Assert.Equal(expected, actual);
    }

    private static void GlowRef(ref RgbColor dst, RgbColor col, float inten)
    {
        inten = Math.Clamp(inten, 0f, 1f);
        var fg = new RgbColor(col.R, col.G, col.B, (byte)(inten * 255f + 0.5f));
        if (fg.A == 255) { dst = fg; return; }
        if (fg.A == 0 || dst.A == 0) { if (fg.A != 0) dst = fg; return; }
        dst = LinearRgba.Compose(LinearRgba.FromRgb(fg), LinearRgba.FromRgb(dst)).ToSrgb();
    }

    [Fact]
    public void RippleEffect_InterferenceSinglePulseConstructiveAndDestructive()
    {
        var leds = TestLayouts.Generic().Leds;
        Dictionary<string, string> P() => new()
        {
            ["interference"] = "true", ["colorMode"] = "single", ["color"] = "#ffffff",
            ["shape"] = "circle", ["falloff"] = "hold", ["width"] = "0.15",
            ["wavelength"] = "0.12", ["speed"] = "0.45", ["retriggerMode"] = "stack",
        };
        var origin = leds[leds.Length / 2];
        var ctx = new EffectContext(0.5, 0.016f, leds);

        var single = Configure(new RippleEffect(), P());
        single.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, 0.0);
        var singleFrame = new RgbColor[leds.Length];
        single.Render(singleFrame, ctx);
        Assert.True(singleFrame.Max(c => c.R) > 80); // 单脉冲不退化

        var constructive = Configure(new RippleEffect(), P());
        constructive.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, 0.0);
        constructive.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, 0.0);
        var conFrame = new RgbColor[leds.Length];
        constructive.Render(conFrame, ctx);

        float aspect = ctx.Aspect;
        float expand = (0.12f + 0.45f * 0.75f) * aspect;
        float halfPeriodDelay = 0.12f / (2f * expand);
        Assert.True(halfPeriodDelay < 0.3f);
        var destructive = Configure(new RippleEffect(), P());
        destructive.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, 0.0);
        destructive.Trigger(origin.Index, origin.Zone, origin.X, origin.Y, halfPeriodDelay);
        var desFrame = new RgbColor[leds.Length];
        destructive.Render(desFrame, ctx);

        int probe = -1;
        for (int i = 0; i < leds.Length; i++)
        {
            if (singleFrame[i].R is >= 15 and <= 50) { probe = i; break; }
        }
        Assert.True(probe >= 0, "Expected an unsaturated ring LED probe point.");
        Assert.True(conFrame[probe].R >= singleFrame[probe].R * 3); // 同相相长（Σ² 约为单脉冲 4 倍）
        Assert.True(desFrame[probe].R < conFrame[probe].R / 4 && desFrame[probe].R < singleFrame[probe].R); // 反相相消
    }

    [Fact]
    public void ReactiveEffect_PulseCountCapsOnRetriggersAndReturnsToZeroAfterExpiry()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new ReactiveEffect(), new()
        {
            ["style"] = "zone",
            ["retriggerMode"] = "stack",
            ["speed"] = "0.45",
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
    public void ReactiveEffect_HoldPulseExpiresAfterReleaseAndCountDropsToZero()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new ReactiveEffect(), new()
        {
            ["style"] = "key",
            ["holdWhilePressed"] = "true",
            ["speed"] = "0.45",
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
    }

    [Fact]
    public void ReactiveEffect_HoldSameKeyRetriggersKeepSingleHeldPulse()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new ReactiveEffect(), new()
        {
            ["style"] = "key",
            ["holdWhilePressed"] = "true",
            ["speed"] = "0.45",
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
    public void ReactiveEffect_HoldFullCapacityProtectsPressedKeysAndRejectsExtra()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new ReactiveEffect(), new()
        {
            ["style"] = "key",
            ["holdWhilePressed"] = "true",
            ["retriggerMode"] = "stack",
            ["speed"] = "0.45",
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
    public void ReactiveEffect_NonHoldRapidRetriggersKeepRingOverwriteBehavior()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = Configure(new ReactiveEffect(), new()
        {
            ["style"] = "key",
            ["holdWhilePressed"] = "false",
            ["retriggerMode"] = "stack",
            ["speed"] = "0.45",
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
}
