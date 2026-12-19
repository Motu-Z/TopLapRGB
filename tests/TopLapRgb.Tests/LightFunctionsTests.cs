using TopLapRgb.Core;
using Xunit;

namespace TopLapRgb.Tests;

public class LightFunctionsTests
{
    [Fact]
    public void Waveform_WrapsPhaseAndStaysInRange()
    {
        foreach (var kind in Enum.GetValues<WaveformKind>())
        {
            Assert.Equal(Waveform.Eval(kind, 0.25f), Waveform.Eval(kind, 4.25f), 4);
            Assert.Equal(Waveform.Eval(kind, 0.25f), Waveform.Eval(kind, -3.75f), 4);
            for (float p = -2f; p <= 3f; p += 0.07f)
            {
                float v = Waveform.Eval(kind, p);
                Assert.InRange(v, 0f, 1f);
            }
        }
    }

    [Fact]
    public void Waveform_SinMatchesLegacyBreathingCurve()
    {
        Assert.Equal(0f, Waveform.Eval(WaveformKind.Sin, 0f), 5);
        Assert.Equal(1f, Waveform.Eval(WaveformKind.Sin, 0.5f), 5);
        for (float p = 0f; p < 1f; p += 0.031f)
            Assert.Equal(0.5f - 0.5f * MathF.Cos(p * MathF.Tau), Waveform.Eval(WaveformKind.Sin, p), 5);
    }

    [Fact]
    public void Falloff_EndpointsAndMonotonic()
    {
        foreach (var kind in Enum.GetValues<FalloffKind>())
        {
            Assert.Equal(1f, Falloff.Eval(kind, 0f));
            Assert.Equal(0f, Falloff.Eval(kind, 1f));
            float prev = 1f;
            for (int i = 1; i < 20; i++)
            {
                float v = Falloff.Eval(kind, i / 20f);
                Assert.InRange(v, 0f, 1f);
                Assert.True(v <= prev, $"{kind} increased at t={i / 20f}");
                prev = v;
            }
        }
    }

    [Fact]
    public void Shape_DistanceSemanticsAndMissesReturnInfinity()
    {
        Assert.Equal(5f, Shape.EvalDistance(ShapeKind.Circle, 3f, 4f, false), 4);
        Assert.Equal(7f, Shape.EvalDistance(ShapeKind.Diamond, 3f, 4f, false), 4);
        Assert.Equal(4f, Shape.EvalDistance(ShapeKind.Square, 3f, 4f, false), 4);

        Assert.Equal(0.1f, Shape.EvalDistance(ShapeKind.Cross, 0.1f, 0.2f, true), 4);
        Assert.Equal(0.2f, Shape.EvalDistance(ShapeKind.Cross, 0.01f, 0.2f, false), 4);
        Assert.Equal(float.PositiveInfinity, Shape.EvalDistance(ShapeKind.Cross, 0.1f, 0.2f, false));
        Assert.Equal(float.PositiveInfinity, Shape.EvalDistance(ShapeKind.Cross, 0.05f, 0.2f, false, 0.045f));

        Assert.Equal(0.1f, Shape.EvalDistance(ShapeKind.Row, 0.1f, 0.2f, true), 4);
        Assert.Equal(float.PositiveInfinity, Shape.EvalDistance(ShapeKind.Row, 0.1f, 0.2f, false));
        Assert.Equal(0.2f, Shape.EvalDistance(ShapeKind.Column, 0.01f, 0.2f, false), 4);
        Assert.Equal(float.PositiveInfinity, Shape.EvalDistance(ShapeKind.Column, 0.1f, 0.2f, false));
    }

    [Fact]
    public void OptionTables_MatchFrontendValues()
    {
        Assert.Equal(["正弦", "三角波", "方波", "锯齿波", "缓入缓出"], Waveform.Options);
        Assert.Equal(["圆形", "十字", "单行", "单列"], Shape.Options);
        Assert.Equal(["平滑", "线性", "指数", "急促"], Falloff.Options);

        Assert.Equal(WaveformKind.Saw, (WaveformKind)Array.IndexOf(Waveform.Options, "锯齿波"));
        Assert.Equal(ShapeKind.Cross, (ShapeKind)Array.IndexOf(Shape.Options, "十字"));
        Assert.Equal(ShapeKind.Row, (ShapeKind)Array.IndexOf(Shape.Options, "单行"));
        Assert.Equal(ShapeKind.Column, (ShapeKind)Array.IndexOf(Shape.Options, "单列"));
        Assert.Equal(FalloffKind.Smoothstep, (FalloffKind)Array.IndexOf(Falloff.Options, "平滑"));
        Assert.Equal(FalloffKind.Linear, (FalloffKind)Array.IndexOf(Falloff.Options, "线性"));
        Assert.Equal(FalloffKind.Exp, (FalloffKind)Array.IndexOf(Falloff.Options, "指数"));
        Assert.Equal(FalloffKind.EaseOutQuad, (FalloffKind)Array.IndexOf(Falloff.Options, "急促"));
    }
}
