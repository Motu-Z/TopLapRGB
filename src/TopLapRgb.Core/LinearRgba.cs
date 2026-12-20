namespace TopLapRgb.Core;

/// <summary>预乘线性光 RGBA（0..1）。灯效与合成只在 LinearRgba 上计算，出口各自做一次量化。</summary>
public readonly record struct LinearRgba(float R, float G, float B, float A)
{
    private const int LutSize = 4096;
    private const float DefaultPwmGamma = 2.2f;
    private static readonly float[] SrgbToLinearTable = BuildSrgbToLinear();
    private static readonly byte[] LinearToSrgbTable = BuildLinearToSrgb();
    private static readonly byte[] LinearToPwmTable = BuildLinearToPwm(DefaultPwmGamma);

    public static LinearRgba Transparent => default;

    public static float SrgbToLinear(byte value) => SrgbToLinearTable[value];

    public static float ToLinear(float srgb)
    {
        srgb = Math.Clamp(srgb, 0f, 1f);
        return srgb <= 0.04045f ? srgb / 12.92f : MathF.Pow((srgb + 0.055f) / 1.055f, 2.4f);
    }

    public static float ToSrgb(float linear)
    {
        linear = Math.Clamp(linear, 0f, 1f);
        return linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
    }

    public static byte ToSrgbByte(float linear) => LinearToSrgbTable[LutIndex(linear)];

    public static byte ToPwmByte(float linear) => LinearToPwmTable[LutIndex(linear)];

    /// <summary>不透明 sRGB 字节 → 预乘线性光；opacity 为额外透明度乘数。</summary>
    public static LinearRgba FromRgb(RgbColor c, float opacity = 1f)
    {
        float a = c.A * (1f / 255f) * Math.Clamp(opacity, 0f, 1f);
        return new LinearRgba(SrgbToLinearTable[c.R] * a, SrgbToLinearTable[c.G] * a, SrgbToLinearTable[c.B] * a, a);
    }

    /// <summary>Porter-Duff source-over（预乘）：fg 叠在 bg 之上。</summary>
    public static LinearRgba Compose(in LinearRgba fg, in LinearRgba bg)
    {
        float inv = 1f - Math.Clamp(fg.A, 0f, 1f);
        return new LinearRgba(
            fg.R + bg.R * inv,
            fg.G + bg.G * inv,
            fg.B + bg.B * inv,
            fg.A + bg.A * inv);
    }

    public LinearRgba Over(in LinearRgba background) => Compose(this, background);

    /// <summary>预乘色按比例缩放（保持 Alpha，不改变预乘不变量方向）。</summary>
    public LinearRgba Scale(float factor) => new(R * factor, G * factor, B * factor, A);

    public static LinearRgba Lerp(in LinearRgba a, in LinearRgba b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new LinearRgba(
            a.R + (b.R - a.R) * t,
            a.G + (b.G - a.G) * t,
            a.B + (b.B - a.B) * t,
            a.A + (b.A - a.A) * t);
    }

    /// <summary>反预乘后编码为 sRGB 字节并量化 Alpha。</summary>
    public RgbColor ToSrgb()
    {
        if (A <= 0f) return RgbColor.Transparent;
        float inv = 1f / A;
        return new RgbColor(
            ToSrgbByte(R * inv), ToSrgbByte(G * inv), ToSrgbByte(B * inv),
            RgbColor.ToByte(Math.Clamp(A, 0f, 1f) * 255f));
    }

    /// <summary>预乘线性帧叠在黑色上，输出不透明 sRGB 预览字节。</summary>
    public RgbColor ToOpaqueSrgb() =>
        new(ToSrgbByte(R), ToSrgbByte(G), ToSrgbByte(B), 255);

    /// <summary>驱动出口：预乘线性 → PWM 字节（γ≈2.2 查表）。</summary>
    public RgbColor ToPwm() =>
        new(ToPwmByte(R), ToPwmByte(G), ToPwmByte(B), 255);

    private static int LutIndex(float linear)
    {
        if (!(linear > 0f)) return 0;
        if (linear >= 1f) return LutSize - 1;
        return (int)(linear * (LutSize - 1) + 0.5f);
    }

    private static float[] BuildSrgbToLinear()
    {
        var table = new float[256];
        for (int i = 0; i < table.Length; i++)
        {
            float c = i / 255f;
            table[i] = c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        }
        return table;
    }

    private static byte[] BuildLinearToSrgb()
    {
        var table = new byte[LutSize];
        for (int i = 0; i < table.Length; i++) table[i] = RgbColor.ToByte(ToSrgb(i / (float)(LutSize - 1)) * 255f);
        return table;
    }

    private static byte[] BuildLinearToPwm(float gamma)
    {
        var table = new byte[LutSize];
        float inv = 1f / gamma;
        for (int i = 0; i < table.Length; i++)
        {
            float c = i / (float)(LutSize - 1);
            table[i] = RgbColor.ToByte(MathF.Pow(c, inv) * 255f);
        }
        return table;
    }
}
