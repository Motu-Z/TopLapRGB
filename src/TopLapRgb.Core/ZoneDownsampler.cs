namespace TopLapRgb.Core;

public static class ZoneDownsampler
{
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
            int zone = Math.Clamp((int)(leds[i].X * zoneCount), 0, zoneCount - 1);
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
                ? new RgbColor(0, 0, 0, 255)
                : new RgbColor(RgbColor.ToByte(rs[z] / n), RgbColor.ToByte(gs[z] / n), RgbColor.ToByte(bs[z] / n), 255);
        }
    }

    public static void Downsample(ReadOnlySpan<RgbColor> pixels, KeyboardLayout layout, int zoneCount, Span<RgbColor> zones) =>
        Downsample(pixels, layout.Leds, zoneCount, zones);
}
