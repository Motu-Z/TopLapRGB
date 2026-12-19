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
    Linear,
    Smoothstep,
    Exp,
    EaseOutQuad,
}

public enum ShapeKind
{
    Circle,
    Diamond,
    Square,
    Cross,
    Row,
    Column,
}

public static class Waveform
{
    public static readonly string[] Options = ["正弦", "三角波", "方波", "锯齿波", "缓入缓出"];

    public static WaveformKind Parse(string? option) => option switch
    {
        "三角波" => WaveformKind.Triangle,
        "方波" => WaveformKind.Square,
        "锯齿波" => WaveformKind.Saw,
        "缓入缓出" => WaveformKind.Heartbeat,
        _ => WaveformKind.Sin,
    };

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
                float v = Beat(p, 0.14f, 0.07f) * 0.65f + Beat(p, 0.36f, 0.09f);
                return v > 1f ? 1f : v;
            }
            default:
                return 0.5f - 0.5f * MathF.Cos(p * MathF.Tau);
        }
    }

    private static float Beat(float p, float center, float width)
    {
        float d = (p - center) / width;
        return MathF.Exp(-d * d);
    }
}

public static class Falloff
{
    public static readonly string[] Options = ["平滑", "线性", "指数", "急促"];
    internal const float ExpDecayK = 4.6051702f;

    public static FalloffKind Parse(string? option) => option switch
    {
        "平滑" => FalloffKind.Smoothstep,
        "指数" => FalloffKind.Exp,
        "急促" => FalloffKind.EaseOutQuad,
        _ => FalloffKind.Linear,
    };

    public static float Eval(FalloffKind kind, float t01)
    {
        if (!(t01 > 0f)) return 1f;
        if (t01 >= 1f) return 0f;
        switch (kind)
        {
            case FalloffKind.Smoothstep:
                return 1f - t01 * t01 * (3f - 2f * t01);
            case FalloffKind.Exp:
                return MathF.Exp(-ExpDecayK * t01);
            case FalloffKind.EaseOutQuad:
            {
                float inv = 1f - t01;
                return inv * inv;
            }
            default:
                return 1f - t01;
        }
    }
}

public static class Shape
{
    public static readonly string[] Options = ["圆形", "十字", "单行", "单列"];

    public static ShapeKind Parse(string? option) => option switch
    {
        "十字" => ShapeKind.Cross,
        "单行" => ShapeKind.Row,
        "单列" => ShapeKind.Column,
        "菱形" => ShapeKind.Diamond,
        "方形" => ShapeKind.Square,
        _ => ShapeKind.Circle,
    };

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

    public static float DecayLevel(double age, float rate, FalloffKind falloff)
    {
        if (age <= 0) return 1f;
        if (age > 8) return 0f;
        if (falloff == FalloffKind.Exp) return MathF.Exp(-(float)age * rate);
        float t = (float)(age * rate / Falloff.ExpDecayK);
        return Falloff.Eval(falloff, t);
    }
}
