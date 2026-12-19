using TopLapRgb.Core;
using Xunit;

namespace TopLapRgb.Tests;

public class ZoneDownsamplerTests
{
    private static byte LinearMean(byte a, byte b)
    {
        double la = ToLinear(a), lb = ToLinear(b);
        return ToSrgb((la + lb) / 2);
    }

    private static byte LinearMeanAll(IEnumerable<byte> values)
    {
        double sum = 0;
        int n = 0;
        foreach (byte v in values)
        {
            sum += ToLinear(v);
            n++;
        }
        return ToSrgb(sum / n);
    }

    private static double ToLinear(byte v)
    {
        double c = v / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static byte ToSrgb(double linear)
    {
        double c = linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1.0 / 2.4) - 0.055;
        return (byte)Math.Floor(c * 255.0 + 0.5);
    }

    [Fact]
    public void Downsample_FourZoneAndSingleZoneAverageLedsInLinearLight()
    {
        var layout = TestLayouts.Generic();
        var pixels = new RgbColor[layout.Leds.Length];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = new RgbColor((byte)(layout.Leds[i].Zone * 60), 10, 20);

        var zones = new RgbColor[4];
        ZoneDownsampler.Downsample(pixels, layout, 4, zones);
        for (int z = 0; z < 4; z++)
        {
            Assert.InRange(zones[z].R, z * 60 - 1, z * 60 + 1);
            Assert.Equal(10, zones[z].G);
            Assert.Equal(20, zones[z].B);
        }

        var tiny = TestLayouts.Tiny(); // 8 LEDs, 4 columns of 2
        RgbColor[] palette =
        [
            new(10, 20, 30), new(110, 120, 130),
            new(40, 50, 60), new(140, 150, 160),
            new(70, 80, 90), new(170, 180, 190),
            new(100, 110, 120), new(200, 210, 220),
        ];
        var four = new RgbColor[4];
        ZoneDownsampler.Downsample(palette, tiny, 4, four);
        Assert.Equal(new RgbColor(
            LinearMean(10, 70), LinearMean(20, 80), LinearMean(30, 90), 255), four[0]);
        Assert.Equal(new RgbColor(
            LinearMean(110, 170), LinearMean(120, 180), LinearMean(130, 190), 255), four[1]);
        Assert.Equal(new RgbColor(
            LinearMean(40, 100), LinearMean(50, 110), LinearMean(60, 120), 255), four[2]);
        Assert.Equal(new RgbColor(
            LinearMean(140, 200), LinearMean(150, 210), LinearMean(160, 220), 255), four[3]);

        var one = new RgbColor[1];
        ZoneDownsampler.Downsample(palette, tiny, 1, one);
        int expectedR = LinearMeanAll(palette.Select(c => c.R));
        int expectedG = LinearMeanAll(palette.Select(c => c.G));
        int expectedB = LinearMeanAll(palette.Select(c => c.B));
        Assert.InRange(one[0].R, expectedR - 1, expectedR + 1);
        Assert.InRange(one[0].G, expectedG - 1, expectedG + 1);
        Assert.InRange(one[0].B, expectedB - 1, expectedB + 1);
    }

    [Fact]
    public void Downsample_BucketsByLedPointZoneNotXAndAveragesLinearLight()
    {
        const string json = """
        {
          "id": "zone-bucket",
          "name": "Zone Bucket",
          "width": 1,
          "height": 1,
          "zones": [ { "id": 0, "name": "Z0" }, { "id": 1, "name": "Z1" } ],
          "leds": [
            { "index": 0, "id": "k0", "label": "K0", "x": 0.1, "y": 0.5, "width": 0.1, "height": 0.1, "zone": 0 },
            { "index": 1, "id": "k1", "label": "K1", "x": 0.9, "y": 0.5, "width": 0.1, "height": 0.1, "zone": 0 },
            { "index": 2, "id": "k2", "label": "K2", "x": 0.2, "y": 0.5, "width": 0.1, "height": 0.1, "zone": 1 },
            { "index": 3, "id": "k3", "label": "K3", "x": 0.8, "y": 0.5, "width": 0.1, "height": 0.1, "zone": 1 }
          ]
        }
        """;
        var layout = KeyboardLayout.FromJson(json);
        RgbColor[] pixels =
        [
            new(0, 0, 0), new(255, 255, 255),
            new(0, 0, 0), new(0, 0, 0),
        ];
        var zones = new RgbColor[2];
        ZoneDownsampler.Downsample(pixels, layout, 2, zones);
        Assert.Equal(new RgbColor(188, 188, 188, 255), zones[0]);
        Assert.Equal(new RgbColor(0, 0, 0, 255), zones[1]);
    }

    [Fact]
    public void TongfangLayout_GroupsTallKeysAndArrowsIntoSixRows()
    {
        var layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("tongfang-ansi-101.json"));
        var byId = layout.Leds.ToDictionary(l => l.Id);
        Assert.Equal(6, layout.Leds[0].Rows);
        Assert.Equal(0, byId["Esc"].Row);
        Assert.Equal(1, byId["D1"].Row);
        Assert.Equal(2, byId["NumPlus"].Row);
        Assert.Equal(3, byId["Num6"].Row);
        Assert.Equal(4, byId["NumEnter"].Row);
        Assert.Equal(5, byId["CtrlL"].Row);
        Assert.Equal(5, byId["Up"].Row);
        Assert.Equal(5, byId["Right"].Row);
        Assert.Equal(12, byId["Right"].Col);
        Assert.Equal(13, byId["Right"].RowLen);
    }

    [Fact]
    public void GenericLayout_LetterKeyLabelsMatchIds()
    {
        var layout = TestLayouts.Generic();
        Assert.Equal("generic-ansi-102", layout.Id);
        Assert.Equal(102, layout.Leds.Length);
        Assert.Equal("CapsLock", layout.Leds[58].Id);
        Assert.Equal("Caps", layout.Leds[58].Label);
        AssertRowMatches(layout, row: 2, firstLed: 39, expected: ["Tab", "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P"]);
        AssertRowMatches(layout, row: 3, firstLed: 59, expected: ["A", "S", "D", "F", "G", "H", "J", "K", "L"]);

        static void AssertRowMatches(KeyboardLayout layout, int row, int firstLed, string[] expected)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                var led = layout.Leds[firstLed + i];
                Assert.Equal(row, led.Row);
                Assert.Equal(expected[i], led.Id);
                Assert.Equal(expected[i], led.Label);
            }
        }
    }
}
