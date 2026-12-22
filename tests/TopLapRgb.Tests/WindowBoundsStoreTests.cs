using TopLapRgb.App;
using Xunit;

namespace TopLapRgb.Tests;

public class WindowBoundsStoreTests
{
    private const int Left = 0;
    private const int Top = 0;
    private const int Right = 1920;
    private const int Bottom = 1080;

    [Fact]
    public void Sanitize_BelowMinimum_ClampsToMinimum()
    {
        var result = WindowBoundsStore.Sanitize(new WindowBounds(100, 100, 200, 200), Left, Top, Right, Bottom);

        Assert.Equal(new WindowBounds(100, 100, WindowBoundsStore.MinWidth, WindowBoundsStore.MinHeight), result);
    }

    [Fact]
    public void Sanitize_LargerThanWorkspace_FillsWorkspace()
    {
        var result = WindowBoundsStore.Sanitize(new WindowBounds(1500, 900, 3000, 3000), Left, Top, Right, Bottom);

        Assert.Equal(new WindowBounds(0, 0, Right, Bottom), result);
    }

    [Fact]
    public void Sanitize_NegativeCoordinates_ClampsIntoWorkspace()
    {
        var result = WindowBoundsStore.Sanitize(new WindowBounds(-3000, -200, 800, 600), Left, Top, Right, Bottom);

        Assert.Equal(new WindowBounds(0, 0, 800, WindowBoundsStore.MinHeight), result);
    }

    [Fact]
    public void Sanitize_NegativeMonitorWorkspace_KeepsOriginInside()
    {
        var result = WindowBoundsStore.Sanitize(new WindowBounds(-100, -100, 800, 600), -1920, 0, 0, 1080);

        Assert.Equal(new WindowBounds(-800, 0, 800, WindowBoundsStore.MinHeight), result);
    }

    [Fact]
    public void Sanitize_InvalidWorkspace_ReturnsNull()
    {
        Assert.Null(WindowBoundsStore.Sanitize(new WindowBounds(0, 0, 800, 600), 10, 10, 10, 1080));
    }
}
