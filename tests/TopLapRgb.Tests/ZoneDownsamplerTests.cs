using TopLapRgb.Core;
using Xunit;

namespace TopLapRgb.Tests;

public class ZoneDownsamplerTests
{
    private const float Eps = 1e-5f;

    private static LinearRgba Pixel(byte r, byte g, byte b) => LinearRgba.FromRgb(new RgbColor(r, g, b, 255));

    private static float LinearMean(byte a, byte b) =>
        (LinearRgba.SrgbToLinear(a) + LinearRgba.SrgbToLinear(b)) / 2f;

    private static float LinearMeanAll(IEnumerable<byte> values)
    {
        float sum = 0f;
        int n = 0;
        foreach (byte v in values)
        {
            sum += LinearRgba.SrgbToLinear(v);
            n++;
        }
        return sum / n;
    }

    [Fact]
    public void Downsample_FourZoneAndSingleZoneAverageLedsInLinearLight()
    {
        var layout = TestLayouts.Generic();
        var pixels = new LinearRgba[layout.Leds.Length];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = Pixel((byte)(layout.Leds[i].Zone * 60), 10, 20);

        var zones = new LinearRgba[4];
        ZoneDownsampler.Downsample(pixels, layout, 4, zones);
        for (int z = 0; z < 4; z++)
        {
            Assert.InRange(zones[z].R, LinearRgba.SrgbToLinear((byte)(z * 60)) - Eps, LinearRgba.SrgbToLinear((byte)(z * 60)) + Eps);
            Assert.InRange(zones[z].G, LinearRgba.SrgbToLinear(10) - Eps, LinearRgba.SrgbToLinear(10) + Eps);
            Assert.InRange(zones[z].B, LinearRgba.SrgbToLinear(20) - Eps, LinearRgba.SrgbToLinear(20) + Eps);
            Assert.Equal(1f, zones[z].A);
        }

        var tiny = TestLayouts.Tiny(); // 8 LEDs, 4 columns of 2
        RgbColor[] palette =
        [
            new(10, 20, 30), new(110, 120, 130),
            new(40, 50, 60), new(140, 150, 160),
            new(70, 80, 90), new(170, 180, 190),
            new(100, 110, 120), new(200, 210, 220),
        ];
        var paletteLinear = palette.Select(c => LinearRgba.FromRgb(c)).ToArray();
        var four = new LinearRgba[4];
        ZoneDownsampler.Downsample(paletteLinear, tiny, 4, four);
        Assert.Equal(new LinearRgba(
            LinearMean(10, 70), LinearMean(20, 80), LinearMean(30, 90), 1f), four[0]);
        Assert.Equal(new LinearRgba(
            LinearMean(110, 170), LinearMean(120, 180), LinearMean(130, 190), 1f), four[1]);
        Assert.Equal(new LinearRgba(
            LinearMean(40, 100), LinearMean(50, 110), LinearMean(60, 120), 1f), four[2]);
        Assert.Equal(new LinearRgba(
            LinearMean(140, 200), LinearMean(150, 210), LinearMean(160, 220), 1f), four[3]);

        var one = new LinearRgba[1];
        ZoneDownsampler.Downsample(paletteLinear, tiny, 1, one);
        float expectedR = LinearMeanAll(palette.Select(c => c.R));
        float expectedG = LinearMeanAll(palette.Select(c => c.G));
        float expectedB = LinearMeanAll(palette.Select(c => c.B));
        Assert.InRange(one[0].R, expectedR - Eps, expectedR + Eps);
        Assert.InRange(one[0].G, expectedG - Eps, expectedG + Eps);
        Assert.InRange(one[0].B, expectedB - Eps, expectedB + Eps);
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
        LinearRgba[] pixels =
        [
            Pixel(0, 0, 0), Pixel(255, 255, 255),
            Pixel(0, 0, 0), Pixel(0, 0, 0),
        ];
        var zones = new LinearRgba[2];
        ZoneDownsampler.Downsample(pixels, layout, 2, zones);
        Assert.Equal(new LinearRgba(0.5f, 0.5f, 0.5f, 1f), zones[0]);
        Assert.Equal(new LinearRgba(0f, 0f, 0f, 1f), zones[1]);
        Assert.Equal(188, zones[0].ToOpaqueSrgb().R);
    }

    [Fact]
    public void TongfangLayout_GroupsTallKeysAndArrowClusterIntoSevenRows()
    {
        var layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("tongfang-ansi-101.json"));
        var byId = layout.Leds.ToDictionary(l => l.Id);
        Assert.Equal(7, layout.Leds[0].Rows);
        Assert.Equal(0, byId["Esc"].Row);
        Assert.Equal(1, byId["D1"].Row);
        Assert.Equal(2, byId["NumPlus"].Row);
        Assert.Equal(3, byId["Num6"].Row);
        Assert.Equal(4, byId["NumEnter"].Row);
        Assert.Equal(5, byId["CtrlL"].Row);
        Assert.Equal(5, byId["Up"].Row);
        Assert.Equal(6, byId["Right"].Row);
        Assert.Equal(2, byId["Right"].Col);
        Assert.Equal(3, byId["Right"].RowLen);
    }

    [Fact]
    public void GenericLayout_LetterKeyLabelsMatchIds()
    {
        var layout = TestLayouts.Generic();
        Assert.Equal("generic-ansi-104", layout.Id);
        Assert.Equal(104, layout.Leds.Length);
        Assert.Equal("CapsLock", layout.Leds[58].Id);
        Assert.Equal("Caps", layout.Leds[58].Label);
        AssertRowMatches(layout, row: 2, firstLed: 37, expected: ["Tab", "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P"]);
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

    [Fact]
    public void NormalizedLayout_ScalesCoordinatesByCanvasSize()
    {
        const string json = """
        {
          "id": "scaled",
          "name": "Scaled",
          "width": 2.0,
          "height": 1.0,
          "coordOrigin": "topLeft",
          "zones": [ { "id": 0, "name": "main" } ],
          "leds": [
            { "index": 0, "id": "A", "label": "A", "x": 0.0, "y": 0.0, "width": 1.0, "height": 0.5, "zone": 0 },
            { "index": 1, "id": "B", "label": "B", "x": 1.0, "y": 0.5, "width": 1.0, "height": 0.5, "zone": 0 }
          ]
        }
        """;
        var layout = KeyboardLayout.FromJson(json);
        var a = layout.Leds[0];
        Assert.Equal(0.25f, a.X, 4);
        Assert.Equal(0.25f, a.Y, 4);
        Assert.Equal(0.5f, a.Width, 4);
        Assert.Equal(0.5f, a.Height, 4);
        var b = layout.Leds[1];
        Assert.Equal(0.75f, b.X, 4);
        Assert.Equal(0.75f, b.Y, 4);
        Assert.Equal(0.5f, b.Width, 4);
        Assert.Equal(0.5f, b.Height, 4);
    }
}
