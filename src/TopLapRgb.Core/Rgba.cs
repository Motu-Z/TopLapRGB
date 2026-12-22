namespace TopLapRgb.Core;

public enum BlendMode
{
    Normal,
    Add,
    Screen,
    Multiply,
}

public static class Rgba
{
    /// <summary>线性光预乘合成；Normal 为 Porter-Duff source-over，dst 为不透明底时结果保持不透明。</summary>
    public static void Blend(ref LinearRgba dst, RgbColor src, BlendMode mode, float opacity, bool lumaKey)
    {
        if (src.A == 0 || !(opacity > 0f)) return;
        float alpha = src.A * (1f / 255f) * Math.Clamp(opacity, 0f, 1f);
        if (lumaKey)
        {
            float lr = LinearRgba.SrgbToLinear(src.R), lg = LinearRgba.SrgbToLinear(src.G), lb = LinearRgba.SrgbToLinear(src.B);
            alpha *= MathF.Max(lr, MathF.Max(lg, lb));
        }
        if (alpha <= 0f) return;

        float sr = LinearRgba.SrgbToLinear(src.R) * alpha;
        float sg = LinearRgba.SrgbToLinear(src.G) * alpha;
        float sb = LinearRgba.SrgbToLinear(src.B) * alpha;
        float sa = alpha;
        float dr = dst.R, dg = dst.G, db = dst.B, da = dst.A;
        float or, og, ob, oa;
        switch (mode)
        {
            case BlendMode.Normal:
                or = sr + dr * (1f - sa);
                og = sg + dg * (1f - sa);
                ob = sb + db * (1f - sa);
                oa = sa + da * (1f - sa);
                break;
            case BlendMode.Add:
                or = dr + sr;
                og = dg + sg;
                ob = db + sb;
                oa = da;
                break;
            case BlendMode.Screen:
                or = dr + sr - dr * sr;
                og = dg + sg - dg * sg;
                ob = db + sb - db * sb;
                oa = da + sa - da * sa;
                break;
            case BlendMode.Multiply:
                or = dr * (1f - sa + sr);
                og = dg * (1f - sa + sg);
                ob = db * (1f - sa + sb);
                oa = da;
                break;
            default:
                return;
        }
        dst = new LinearRgba(
            Math.Clamp(or, 0f, 1f), Math.Clamp(og, 0f, 1f), Math.Clamp(ob, 0f, 1f), Math.Clamp(oa, 0f, 1f));
    }
}
