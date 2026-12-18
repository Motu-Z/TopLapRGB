namespace TopLapRgb.Core;

public static class ZoneDownsampler
{
    private static readonly float[] SrgbToLinear = BuildLinearTable();

    public static void Downsample(ReadOnlySpan<RgbColor> pixels, ReadOnlySpan<LedPoint> leds, int zoneCount, Span<RgbColor> zones)
    {
        if (zoneCount <= 0 || zoneCount > 16) throw new ArgumentOutOfRangeException(nameof(zoneCount));
        if (zones.Length < zoneCount) throw new ArgumentException("Zone buffer is too small.", nameof(zones));
        if (pixels.Length < leds.Length) throw new ArgumentException("Pixel buffer is shorter than the LED layout.", nameof(pixels));

        Span<int> counts = stackalloc int[zoneCount];
        Span<float> rs = stackalloc float[zoneCount];
        Span<float> gs = stackalloc float[zoneCount];
        Span<float> bs = stackalloc float[zoneCount];

        for (int i = 0; i < leds.Length; i++)
        {
            int zone = Math.Clamp(leds[i].Zone, 0, zoneCount - 1);
            var c = pixels[i];
            counts[zone]++;
            rs[zone] += SrgbToLinear[c.R];
            gs[zone] += SrgbToLinear[c.G];
            bs[zone] += SrgbToLinear[c.B];
        }

        for (int z = 0; z < zoneCount; z++)
        {
            int n = counts[z];
            zones[z] = n == 0
                ? new RgbColor(0, 0, 0, 255)
                : new RgbColor(FromLinear(rs[z] / n), FromLinear(gs[z] / n), FromLinear(bs[z] / n), 255);
        }
    }

    public static void Downsample(ReadOnlySpan<RgbColor> pixels, KeyboardLayout layout, int zoneCount, Span<RgbColor> zones) =>
        Downsample(pixels, layout.Leds, zoneCount, zones);

    private static float[] BuildLinearTable()
    {
        var table = new float[256];
        for (int i = 0; i < table.Length; i++)
        {
            float c = i / 255f;
            table[i] = c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        }
        return table;
    }

    private static byte FromLinear(float linear)
    {
        linear = Math.Clamp(linear, 0f, 1f);
        float c = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
        return RgbColor.ToByte(c * 255f);
    }
}
