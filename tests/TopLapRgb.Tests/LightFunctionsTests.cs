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
    public void Falloff_MatchesClosedFormAndKeepsDuration()
    {
        Assert.Equal(0.5f, Falloff.Eval(FalloffKind.Smoothstep, 0.5f), 5);
        Assert.Equal(0.5f, Falloff.Eval(FalloffKind.Linear, 0.5f), 5);
        Assert.Equal(0.875f, Falloff.Eval(FalloffKind.Hold, 0.5f), 5);
        Assert.Equal((MathF.Exp(-2.5f) - MathF.Exp(-5f)) / (1f - MathF.Exp(-5f)), Falloff.Eval(FalloffKind.Exp, 0.5f), 5);

        // 数值积分验证曲线面积（Exp 归一化后约 0.19，Hold 0.75，其余 0.5）。
        const int steps = 2000;
        foreach (var (kind, expectedArea) in new[]
        {
            (FalloffKind.Smoothstep, 0.5f),
            (FalloffKind.Linear, 0.5f),
            (FalloffKind.Exp, 0.19f),
            (FalloffKind.Hold, 0.75f),
        })
        {
            float area = 0f;
            for (int i = 0; i < steps; i++)
                area += Falloff.Eval(kind, (i + 0.5f) / steps);
            area /= steps;
            Assert.InRange(area, expectedArea - 0.01f, expectedArea + 0.01f);
        }
    }

    [Fact]
    public void Waveform_DerivativeMatchesFiniteDifference()
    {
        const float h = 1e-4f;
        foreach (var kind in new[] { WaveformKind.Sin, WaveformKind.Triangle, WaveformKind.Saw, WaveformKind.Heartbeat })
        {
            for (float p = 0.05f; p < 0.95f; p += 0.03f)
            {
                // 跳过三角波峰谷与心跳封顶附近的不可导点。
                if (kind == WaveformKind.Triangle && MathF.Abs(p - 0.5f) < 0.01f) continue;
                float numeric = (Waveform.Eval(kind, p + h) - Waveform.Eval(kind, p - h)) / (2f * h);
                float analytic = Waveform.Derivative(kind, p);
                if (kind == WaveformKind.Heartbeat && MathF.Abs(analytic) < 1e-4f && MathF.Abs(numeric) > 1f) continue;
                Assert.InRange(MathF.Abs(analytic - numeric), 0f, 0.08f);
            }
        }

        Assert.Equal(1f, Waveform.Derivative(WaveformKind.Square, 0.25f));
        Assert.Equal(-1f, Waveform.Derivative(WaveformKind.Square, 0.75f));
        Assert.Equal(1f, Waveform.Derivative(WaveformKind.Saw, 0.3f), 5);
        Assert.Equal(0f, Waveform.Derivative(WaveformKind.Sin, 0f), 5);
    }

    [Fact]
    public void OptionTables_MatchFrontendValues()
    {
        Assert.Equal(["sine", "triangle", "square", "saw", "heartbeat"], Waveform.Options);
        Assert.Equal(["circle", "cross", "row", "column", "diamond", "square"], Shape.Options);
        Assert.Equal(["smooth", "linear", "exp", "hold"], Falloff.Options);

        Assert.Equal(WaveformKind.Saw, (WaveformKind)Array.IndexOf(Waveform.Options, "saw"));
        Assert.Equal(WaveformKind.Heartbeat, (WaveformKind)Array.IndexOf(Waveform.Options, "heartbeat"));
        Assert.Equal(ShapeKind.Cross, (ShapeKind)Array.IndexOf(Shape.Options, "cross"));
        Assert.Equal(ShapeKind.Row, (ShapeKind)Array.IndexOf(Shape.Options, "row"));
        Assert.Equal(ShapeKind.Column, (ShapeKind)Array.IndexOf(Shape.Options, "column"));
        Assert.Equal(ShapeKind.Diamond, (ShapeKind)Array.IndexOf(Shape.Options, "diamond"));
        Assert.Equal(ShapeKind.Square, (ShapeKind)Array.IndexOf(Shape.Options, "square"));
        Assert.Equal(FalloffKind.Smoothstep, (FalloffKind)Array.IndexOf(Falloff.Options, "smooth"));
        Assert.Equal(FalloffKind.Linear, (FalloffKind)Array.IndexOf(Falloff.Options, "linear"));
        Assert.Equal(FalloffKind.Exp, (FalloffKind)Array.IndexOf(Falloff.Options, "exp"));
        Assert.Equal(FalloffKind.Hold, (FalloffKind)Array.IndexOf(Falloff.Options, "hold"));
    }
}
