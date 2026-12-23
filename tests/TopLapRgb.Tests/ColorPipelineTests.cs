using TopLapRgb.Core;
using Xunit;

namespace TopLapRgb.Tests;

public class ColorPipelineTests
{
    [Fact]
    public void LinearRgba_SrgbRoundTripAndPwmEndpoints()
    {
        for (int v = 0; v < 256; v++)
        {
            byte back = LinearRgba.ToSrgbByte(LinearRgba.SrgbToLinear((byte)v));
            Assert.InRange(Math.Abs(back - v), 0, 1);
        }
        Assert.Equal(0, LinearRgba.ToPwmByte(0f));
        Assert.Equal(255, LinearRgba.ToPwmByte(1f));
        Assert.Equal(128, LinearRgba.ToPwmByte(0.5f)); // 线性光强直接量化，不叠加显示 gamma
        Assert.True(LinearRgba.ToPwmByte(0.25f) < LinearRgba.ToPwmByte(0.5f));
    }

    [Fact]
    public void LinearRgba_FromRgbPremultipliesAndComposeIsSourceOver()
    {
        var fg = LinearRgba.FromRgb(new RgbColor(255, 128, 0, 128));
        Assert.Equal(128f / 255f, fg.A, 5);
        Assert.Equal(fg.A, fg.R, 5);
        Assert.True(fg.G <= fg.A + 1e-5f);
        Assert.True(fg.B <= fg.A + 1e-5f);

        var bg = LinearRgba.FromRgb(new RgbColor(0, 0, 255, 255));
        var over = LinearRgba.Compose(fg, bg);
        Assert.Equal(1f, over.A, 5);
        Assert.Equal(fg.R + bg.R * (1f - fg.A), over.R, 5);
        Assert.Equal(fg.G + bg.G * (1f - fg.A), over.G, 5);
        Assert.Equal(fg.B + bg.B * (1f - fg.A), over.B, 5);

        var halfA = new LinearRgba(0.2f, 0.1f, 0.05f, 0.5f);
        var halfB = new LinearRgba(0.1f, 0.2f, 0.4f, 0.5f);
        var stacked = LinearRgba.Compose(halfA, halfB);
        Assert.Equal(0.5f + 0.5f * 0.5f, stacked.A, 5);
        Assert.Equal(0.2f + 0.1f * 0.5f, stacked.R, 5);

        Assert.Equal(RgbColor.Transparent, LinearRgba.Transparent.ToSrgb());
        Assert.Equal(new RgbColor(255, 0, 0, 255), LinearRgba.FromRgb(new RgbColor(255, 0, 0)).ToOpaqueSrgb());
    }

    [Fact]
    public void RgbaBlend_NormalMatchesPorterDuffSourceOver()
    {
        var dst = LinearRgba.Transparent;
        Rgba.Blend(ref dst, new RgbColor(255, 0, 0, 128), BlendMode.Normal, 1f, false);
        Assert.Equal(128f / 255f, dst.A, 5);
        Assert.Equal(dst.A, dst.R, 5);
        Assert.Equal(0f, dst.G, 5);

        var expected = dst;
        Rgba.Blend(ref dst, new RgbColor(0, 255, 0, 255), BlendMode.Normal, 0.5f, false);
        float sa = 0.5f;
        Assert.Equal(expected.R * (1f - sa), dst.R, 5);
        Assert.Equal(LinearRgba.SrgbToLinear(255) * sa + expected.G * (1f - sa), dst.G, 5);
        Assert.Equal(sa + expected.A * (1f - sa), dst.A, 5);

        var untouched = new LinearRgba(0.1f, 0.2f, 0.3f, 1f);
        Rgba.Blend(ref untouched, RgbColor.Transparent, BlendMode.Normal, 1f, false);
        Assert.Equal(new LinearRgba(0.1f, 0.2f, 0.3f, 1f), untouched);
    }

    [Fact]
    public void RgbaBlend_NonFiniteOpacity_LeavesDestinationUntouched()
    {
        var dst = new LinearRgba(0.1f, 0.2f, 0.3f, 1f);
        Rgba.Blend(ref dst, new RgbColor(255, 0, 0, 255), BlendMode.Normal, float.NaN, false);
        Assert.Equal(new LinearRgba(0.1f, 0.2f, 0.3f, 1f), dst);
    }
}
