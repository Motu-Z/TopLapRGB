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
    public static void Blend(ref RgbColor dst, RgbColor src, BlendMode mode, float opacity, bool lumaKey)
    {
        if (src.A == 0 || opacity <= 0f) return;
        float a = src.A * (1f / 255f) * Math.Clamp(opacity, 0f, 1f);
        if (lumaKey) a *= MathF.Max(src.R, MathF.Max(src.G, src.B)) * (1f / 255f);
        if (a <= 0f) return;

        float sr = src.R, sg = src.G, sb = src.B;
        float dr = dst.R, dg = dst.G, db = dst.B;
        switch (mode)
        {
            case BlendMode.Normal:
                dr += (sr - dr) * a;
                dg += (sg - dg) * a;
                db += (sb - db) * a;
                break;
            case BlendMode.Add:
                dr += sr * a;
                dg += sg * a;
                db += sb * a;
                break;
            case BlendMode.Screen:
                dr = dr + (255f - dr) * (sr * a / 255f);
                dg = dg + (255f - dg) * (sg * a / 255f);
                db = db + (255f - db) * (sb * a / 255f);
                break;
            case BlendMode.Multiply:
                dr *= 1f - a + a * sr / 255f;
                dg *= 1f - a + a * sg / 255f;
                db *= 1f - a + a * sb / 255f;
                break;
        }
        dst = new RgbColor(RgbColor.ToByte(dr), RgbColor.ToByte(dg), RgbColor.ToByte(db), 255);
    }
}
