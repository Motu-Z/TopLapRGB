using System.Globalization;

namespace TopLapRgb.Core;

public readonly record struct RgbColor(byte R, byte G, byte B, byte A = 255)
{
    public static RgbColor Transparent => new(0, 0, 0, 0);

    public static RgbColor FromHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return new RgbColor(0, 0, 0);
        var s = hex.AsSpan().Trim();
        if (s.Length > 0 && s[0] == '#') s = s[1..];
        if (s.Length == 3 || s.Length == 4)
        {
            int r = HexVal(s[0]), g = HexVal(s[1]), b = HexVal(s[2]);
            byte a = s.Length == 4 ? (byte)(HexVal(s[3]) * 17) : (byte)255;
            return new RgbColor((byte)(r * 17), (byte)(g * 17), (byte)(b * 17), a);
        }
        if (s.Length >= 6)
        {
            byte a = s.Length >= 8 ? (byte)(HexVal(s[6]) * 16 + HexVal(s[7])) : (byte)255;
            return new RgbColor(
                (byte)(HexVal(s[0]) * 16 + HexVal(s[1])),
                (byte)(HexVal(s[2]) * 16 + HexVal(s[3])),
                (byte)(HexVal(s[4]) * 16 + HexVal(s[5])), a);
        }
        return new RgbColor(0, 0, 0);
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

    private static int HexVal(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => 0,
    };
}
