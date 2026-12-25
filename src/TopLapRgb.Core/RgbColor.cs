namespace TopLapRgb.Core;

public readonly record struct RgbColor(byte R, byte G, byte B, byte A = 255)
{
    public static RgbColor Transparent => new(0, 0, 0, 0);

    public static bool TryFromHex(string? hex, out RgbColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.AsSpan().Trim();
        if (s.Length > 0 && s[0] == '#') s = s[1..];

        if (s.Length is 3 or 4)
        {
            if (!TryHexVal(s[0], out int r) || !TryHexVal(s[1], out int g) || !TryHexVal(s[2], out int b))
                return false;
            byte a = 255;
            if (s.Length == 4)
            {
                if (!TryHexVal(s[3], out int av)) return false;
                a = (byte)(av * 17);
            }
            color = new RgbColor((byte)(r * 17), (byte)(g * 17), (byte)(b * 17), a);
            return true;
        }

        if (s.Length is 6 or 8)
        {
            if (!TryHexByte(s[0], s[1], out byte r) ||
                !TryHexByte(s[2], s[3], out byte g) ||
                !TryHexByte(s[4], s[5], out byte b))
                return false;
            byte a = 255;
            if (s.Length == 8 && !TryHexByte(s[6], s[7], out a))
                return false;
            color = new RgbColor(r, g, b, a);
            return true;
        }

        return false;
    }

    public static RgbColor FromHex(string? hex, RgbColor fallback) =>
        TryFromHex(hex, out var c) ? c : fallback;

    public static RgbColor FromHex(string? hex)
    {
        if (TryFromHex(hex, out var c)) return c;
        System.Diagnostics.Trace.TraceWarning($"[TopLapRgb] Invalid hex color '{hex}', falling back to Transparent.");
        return Transparent;
    }

    public string ToHex() => $"#{R:x2}{G:x2}{B:x2}";

    // 插值与缩放都在线性光下完成，避免 sRGB 字节域混合产生暗边/发灰。
    public static RgbColor Lerp(RgbColor a, RgbColor b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new RgbColor(
            LinearToSrgbByte(LinearRgba.SrgbToLinear(a.R) + (LinearRgba.SrgbToLinear(b.R) - LinearRgba.SrgbToLinear(a.R)) * t),
            LinearToSrgbByte(LinearRgba.SrgbToLinear(a.G) + (LinearRgba.SrgbToLinear(b.G) - LinearRgba.SrgbToLinear(a.G)) * t),
            LinearToSrgbByte(LinearRgba.SrgbToLinear(a.B) + (LinearRgba.SrgbToLinear(b.B) - LinearRgba.SrgbToLinear(a.B)) * t),
            ToByte(a.A + (b.A - a.A) * t));
    }

    public static RgbColor Scale(RgbColor c, float factor)
    {
        factor = MathF.Max(0f, factor);
        return new RgbColor(
            LinearToSrgbByte(LinearRgba.SrgbToLinear(c.R) * factor),
            LinearToSrgbByte(LinearRgba.SrgbToLinear(c.G) * factor),
            LinearToSrgbByte(LinearRgba.SrgbToLinear(c.B) * factor), c.A);
    }

    private static byte LinearToSrgbByte(float linear) => ToByte(LinearRgba.ToSrgb(linear) * 255f);

    public static RgbColor FromHsv(float h, float s, float v)
    {
        h -= MathF.Floor(h);
        float sector = h * 6f;
        int i = (int)sector;
        float f = sector - i;
        float p = v * (1f - s);
        float q = v * (1f - s * f);
        float t = v * (1f - s * (1f - f));
        float r, g, b;
        switch (i % 6)
        {
            case 0: r = v; g = t; b = p; break;
            case 1: r = q; g = v; b = p; break;
            case 2: r = p; g = v; b = t; break;
            case 3: r = p; g = q; b = v; break;
            case 4: r = t; g = p; b = v; break;
            default: r = v; g = p; b = q; break;
        }
        return new RgbColor(ToByte(r * 255f), ToByte(g * 255f), ToByte(b * 255f));
    }

    internal static byte ToByte(float v) => v <= 0f ? (byte)0 : v >= 255f ? (byte)255 : (byte)(v + 0.5f);

    private static bool TryHexByte(char hi, char lo, out byte value)
    {
        value = 0;
        if (!TryHexVal(hi, out int h) || !TryHexVal(lo, out int l)) return false;
        value = (byte)(h * 16 + l);
        return true;
    }

    private static bool TryHexVal(char c, out int value)
    {
        switch (c)
        {
            case >= '0' and <= '9': value = c - '0'; return true;
            case >= 'a' and <= 'f': value = c - 'a' + 10; return true;
            case >= 'A' and <= 'F': value = c - 'A' + 10; return true;
            default: value = 0; return false;
        }
    }
}
