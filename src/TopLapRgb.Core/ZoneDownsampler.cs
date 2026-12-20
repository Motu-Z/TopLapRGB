namespace TopLapRgb.Core;

public static class ZoneDownsampler
{
    /// <summary>按 LED 所属分区对预乘线性光帧求平均，输出仍为线性光。</summary>
    public static void Downsample(ReadOnlySpan<LinearRgba> pixels, ReadOnlySpan<LedPoint> leds, int zoneCount, Span<LinearRgba> zones)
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
            rs[zone] += c.R;
            gs[zone] += c.G;
            bs[zone] += c.B;
        }

        for (int z = 0; z < zoneCount; z++)
        {
            int n = counts[z];
            zones[z] = n == 0
                ? new LinearRgba(0f, 0f, 0f, 1f)
                : new LinearRgba(rs[z] / n, gs[z] / n, bs[z] / n, 1f);
        }
    }

    public static void Downsample(ReadOnlySpan<LinearRgba> pixels, KeyboardLayout layout, int zoneCount, Span<LinearRgba> zones) =>
        Downsample(pixels, layout.Leds, zoneCount, zones);
}
