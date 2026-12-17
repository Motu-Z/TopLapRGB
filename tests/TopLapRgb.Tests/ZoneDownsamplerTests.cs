using TopLapRgb.Core;
using Xunit;

namespace TopLapRgb.Tests;

public class ZoneDownsamplerTests
{
    [Fact]
    public void Downsample_FourZoneAndSingleZoneAverageLeds()
    {
        var layout = TestLayouts.Generic();
        var pixels = new RgbColor[layout.Leds.Length];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = new RgbColor((byte)(layout.Leds[i].Zone * 60), 10, 20);

        var zones = new RgbColor[4];
        ZoneDownsampler.Downsample(pixels, layout, 4, zones);
        for (int z = 0; z < 4; z++)
        {
            Assert.Equal(z * 60, zones[z].R);
            Assert.Equal(10, zones[z].G);
            Assert.Equal(20, zones[z].B);
        }

        var tiny = TestLayouts.Tiny(); // 8 LEDs, 2 per zone
        RgbColor[] palette =
        [
            new(10, 20, 30), new(110, 120, 130),
            new(40, 50, 60), new(140, 150, 160),
            new(70, 80, 90), new(170, 180, 190),
            new(100, 110, 120), new(200, 210, 220),
        ];
        var four = new RgbColor[4];
        ZoneDownsampler.Downsample(palette, tiny, 4, four);
        Assert.Equal(new RgbColor(40, 50, 60), four[0]);
        Assert.Equal(new RgbColor(140, 150, 160), four[1]);
        Assert.Equal(new RgbColor(70, 80, 90), four[2]);
        Assert.Equal(new RgbColor(170, 180, 190), four[3]);

        var one = new RgbColor[1];
        ZoneDownsampler.Downsample(palette, tiny, 1, one);
        int r = (int)Math.Round(palette.Average(c => c.R), MidpointRounding.AwayFromZero);
        int g = (int)Math.Round(palette.Average(c => c.G), MidpointRounding.AwayFromZero);
        int b = (int)Math.Round(palette.Average(c => c.B), MidpointRounding.AwayFromZero);
        Assert.InRange(one[0].R, r - 1, r + 1);
        Assert.InRange(one[0].G, g - 1, g + 1);
        Assert.InRange(one[0].B, b - 1, b + 1);
    }
}
