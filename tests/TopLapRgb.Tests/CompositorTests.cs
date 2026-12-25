using TopLapRgb.Core;
using Xunit;

namespace TopLapRgb.Tests;

public class CompositorTests
{
    private static LightingState TwoLayers(LayerState bottom, LayerState top, double brightness = 1) => new()
    {
        Brightness = brightness,
        Layers = [bottom, top],
    };

    private static LayerState Solid(string id, string color) => new()
    {
        Id = id,
        Effect = "static-solid",
        Params = new() { ["color"] = color },
    };

    [Fact]
    public void Mask_ClippingLimitsTopLayerToSelectedKeys()
    {
        var bottom = new LayerState
        {
            Id = "base",
            Effect = "static-solid",
            Params = new() { ["color"] = "#ff0000" },
        };
        var top = new LayerState
        {
            Id = "top",
            Effect = "wave",
            Params = new() { ["speed"] = "0.45" },
            Mask = [0, 1, 2, 40, 77],
        };
        var harness = RenderHarness.Create(TwoLayers(bottom, top));
        var frame = harness.FrameAt(0.73);
        var red = new RgbColor(255, 0, 0, 255);
        int[] masked = [0, 1, 2, 40, 77];

        for (int i = 0; i < frame.Length; i++)
        {
            if (masked.Contains(i))
                Assert.NotEqual(red, frame[i]);
            else
                Assert.Equal(red, frame[i]);
        }
    }

    [Fact]
    public void LumaKey_TurnsDarkPixelsTransparent()
    {
        var top = new LayerState
        {
            Id = "top",
            Effect = "static-solid",
            LumaKey = true,
            Params = new() { ["color"] = "#804020" },
        };
        var frame = RenderHarness.Create(new LightingState { Layers = [top] }).FrameAt(0.1);
        var c = frame[0];
        // luma = max(128,64,32)/255 ~= 0.502，乘线性光后出口编码
        Assert.InRange(Math.Abs(c.R - 61), 0, 1);
        Assert.InRange(Math.Abs(c.G - 27), 0, 1);
        Assert.InRange(Math.Abs(c.B - 10), 0, 1);
    }

    [Fact]
    public void TongfangLayout_TopLeftCoordinatesAreNormalized()
    {
        var layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("tongfang-ansi-101.json"));
        Assert.Equal(101, layout.Leds.Length);
        Assert.All(layout.Leds, l =>
        {
            Assert.InRange(l.X - l.Width * 0.5f, -0.0001f, 1.0001f);
            Assert.InRange(l.Y - l.Height * 0.5f, -0.0001f, 1.0001f);
            Assert.InRange(l.X + l.Width * 0.5f, -0.0001f, 1.0001f);
            Assert.InRange(l.Y + l.Height * 0.5f, -0.0001f, 1.0001f);
        });
        float maxY = layout.Leds.Max(l => l.Y + l.Height * 0.5f);
        float maxX = layout.Leds.Max(l => l.X + l.Width * 0.5f);
        Assert.InRange(maxY, 0.999f, 1.001f);
        Assert.InRange(maxX, 0.999f, 1.001f);
    }

    [Fact]
    public void BlendModes_MatchExpectedMath()
    {
        (string Blend, int R, int G, int B)[] cases =
        [
            ("Normal", 102, 72, 146),
            ("Add", 135, 99, 152),
            ("Screen", 133, 98, 149),
            ("Multiply", 95, 69, 56),
        ];
        foreach (var (blend, r, g, b) in cases)
        {
            var bottom = Solid("base", "#806040");
            var top = Solid("top", "#4020c0");
            top.Opacity = 0.5;
            top.Blend = blend;
            var frame = RenderHarness.Create(TwoLayers(bottom, top)).FrameAt(0.5);
            var c = frame[0];
            Assert.InRange(Math.Abs(c.R - r), 0, 1);
            Assert.InRange(Math.Abs(c.G - g), 0, 1);
            Assert.InRange(Math.Abs(c.B - b), 0, 1);
            Assert.Equal(255, c.A);
        }
    }
}
