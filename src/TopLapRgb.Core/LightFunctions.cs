namespace TopLapRgb.Core;

public enum WaveformKind
{
    Sin,
    Triangle,
    Square,
    Saw,
    Heartbeat,
}

public enum FalloffKind
{
    Smoothstep,
    Linear,
    Exp,
    Hold,
}

public enum ShapeKind
{
    Circle,
    Cross,
    Row,
    Column,
    Diamond,
    Square,
}

public static class Waveform
{
    /// <summary>一个完整周期对应的归一化相位长度。</summary>
    public const float Period = 1f;

    public static readonly string[] Options = ["sine", "triangle", "square", "saw", "heartbeat"];

    public static float Eval(WaveformKind kind, float phase01)
    {
        if (!float.IsFinite(phase01)) return 0f;
        float p = phase01 - MathF.Floor(phase01);
        switch (kind)
        {
            case WaveformKind.Triangle:
                return 1f - MathF.Abs(2f * p - 1f);
            case WaveformKind.Square:
                return p < 0.5f ? 1f : 0f;
            case WaveformKind.Saw:
                return p;
            case WaveformKind.Heartbeat:
            {
                float v = Beat(p, Beat1Center, Beat1Width) * Beat1Gain + Beat(p, Beat2Center, Beat2Width);
                return v > 1f ? 1f : v;
            }
            default:
                return 0.5f - 0.5f * MathF.Cos(p * MathF.Tau);
        }
    }

    /// <summary>对归一化相位的闭式导数；方波不连续，约定高电平半周期为正方向、低电平半周期为负方向。</summary>
    public static float Derivative(WaveformKind kind, float phase01)
    {
        if (!float.IsFinite(phase01)) return 0f;
        float p = phase01 - MathF.Floor(phase01);
        switch (kind)
        {
            case WaveformKind.Triangle:
                return p < 0.5f ? 2f : -2f;
            case WaveformKind.Square:
                return p < 0.5f ? 1f : -1f;
            case WaveformKind.Saw:
                return 1f;
            case WaveformKind.Heartbeat:
            {
                float b1 = Beat(p, Beat1Center, Beat1Width);
                float b2 = Beat(p, Beat2Center, Beat2Width);
                if (b1 * Beat1Gain + b2 >= 1f) return 0f;
                float d1 = -2f * (p - Beat1Center) / (Beat1Width * Beat1Width);
                float d2 = -2f * (p - Beat2Center) / (Beat2Width * Beat2Width);
                return Beat1Gain * b1 * d1 + b2 * d2;
            }
            default:
                return MathF.PI * MathF.Sin(p * MathF.Tau);
        }
    }

    private const float Beat1Center = 0.14f;
    private const float Beat1Width = 0.07f;
    private const float Beat1Gain = 0.65f;
    private const float Beat2Center = 0.36f;
    private const float Beat2Width = 0.09f;

    private static float Beat(float p, float center, float width)
    {
        float d = (p - center) / width;
        return MathF.Exp(-d * d);
    }
}

public static class Falloff
{
    public static readonly string[] Options = ["smooth", "linear", "exp", "hold"];
    internal const float ExpDecayK = 5f;
    private const float ExpEnd = 0.006737947f; // e^-5

    public static float Eval(FalloffKind kind, float t01)
    {
        if (!(t01 > 0f)) return 1f;
        if (t01 >= 1f) return 0f;
        switch (kind)
        {
            case FalloffKind.Smoothstep:
                return 1f - t01 * t01 * t01 * (t01 * (6f * t01 - 15f) + 10f);
            case FalloffKind.Exp:
                return (MathF.Exp(-ExpDecayK * t01) - ExpEnd) / (1f - ExpEnd);
            case FalloffKind.Hold:
                return 1f - t01 * t01 * t01;
            default:
                return 1f - t01;
        }
    }
}

public static class Shape
{
    public static readonly string[] Options = ["circle", "cross", "row", "column", "diamond", "square"];

    public static float EvalDistance(ShapeKind kind, float dx, float dy, bool sameRow, float colTolerance = 0.045f)
    {
        float ax = MathF.Abs(dx);
        float ay = MathF.Abs(dy);
        switch (kind)
        {
            case ShapeKind.Diamond:
                return ax + ay;
            case ShapeKind.Square:
                return MathF.Max(ax, ay);
            case ShapeKind.Cross:
                return sameRow ? ax : ax < colTolerance ? ay : float.PositiveInfinity;
            case ShapeKind.Row:
                return sameRow ? ax : float.PositiveInfinity;
            case ShapeKind.Column:
                return ax < colTolerance ? ay : float.PositiveInfinity;
            default:
                return MathF.Sqrt(dx * dx + dy * dy);
        }
    }
}

internal static class PulseFx
{
    public static RgbColor ColorAt(in ColorSet c, float slot) =>
        c.Mode == 0 ? c.C1
        : c.Mode == 1 ? RgbColor.Lerp(c.C1, c.C2, Fx.Fold01(slot * 0.37f))
        : Fx.PaletteAt(c.Pal, c.PalCount, slot * 0.19f, c.Bounce);

    /// <summary>统一生命周期：所有曲线按 t = age / T ∈ [0,1] 求值，T 只由 rate 决定。</summary>
    public static float DecayLevel(double age, float rate, FalloffKind falloff)
    {
        if (age <= 0) return 1f;
        if (age > 8) return 0f;
        if (rate <= 0f) return 1f;
        double t = age * rate / Falloff.ExpDecayK;
        if (t >= 1.0) return 0f;
        return Falloff.Eval(falloff, (float)t);
    }
}
