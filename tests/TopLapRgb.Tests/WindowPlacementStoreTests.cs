using TopLapRgb.App;
using TopLapRgb.Core;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public class WindowPlacementStoreTests
{
    private const int Left = 0;
    private const int Top = 0;
    private const int Right = 1920;
    private const int Bottom = 1080;
    private const int MinWidth = 420;
    private const int MinHeight = 600;

    private static WindowPlacementState State(int x, int y, int w, int h, bool maximized = false) => new()
    {
        X = x,
        Y = y,
        Width = w,
        Height = h,
        Maximized = maximized,
    };

    private static void AssertPlacement(WindowPlacementState? actual, int x, int y, int w, int h, bool maximized = false)
    {
        Assert.NotNull(actual);
        Assert.Equal(x, actual!.X);
        Assert.Equal(y, actual.Y);
        Assert.Equal(w, actual.Width);
        Assert.Equal(h, actual.Height);
        Assert.Equal(maximized, actual.Maximized);
    }

    [Fact]
    public void Sanitize_BelowMinimum_ClampsToMinimum()
    {
        var result = WindowPlacementStore.Sanitize(State(100, 100, 200, 200), Left, Top, Right, Bottom, MinWidth, MinHeight);

        AssertPlacement(result, 100, 100, MinWidth, MinHeight);
    }

    [Fact]
    public void Sanitize_LargerThanWorkspace_FillsWorkspace()
    {
        var result = WindowPlacementStore.Sanitize(State(1500, 900, 3000, 3000), Left, Top, Right, Bottom, MinWidth, MinHeight);

        AssertPlacement(result, 0, 0, Right, Bottom);
    }

    [Fact]
    public void Sanitize_NegativeCoordinates_ClampsIntoWorkspace()
    {
        var result = WindowPlacementStore.Sanitize(State(-3000, -200, 800, 600), Left, Top, Right, Bottom, MinWidth, MinHeight);

        AssertPlacement(result, 0, 0, 800, 600);
    }

    [Fact]
    public void Sanitize_NegativeMonitorWorkspace_KeepsOriginInside()
    {
        var result = WindowPlacementStore.Sanitize(State(-100, -100, 800, 600), -1920, 0, 0, 1080, MinWidth, MinHeight);

        AssertPlacement(result, -800, 0, 800, 600);
    }

    [Fact]
    public void Sanitize_InvalidWorkspace_ReturnsNull()
    {
        Assert.Null(WindowPlacementStore.Sanitize(State(0, 0, 800, 600), 10, 10, 10, 1080, MinWidth, MinHeight));
    }

    [Fact]
    public void Sanitize_MinimizedSentinelOrInvalidSize_ReturnsNull()
    {
        Assert.Null(WindowPlacementStore.Sanitize(State(-32000, -32000, 800, 600), Left, Top, Right, Bottom, MinWidth, MinHeight));
        Assert.Null(WindowPlacementStore.Sanitize(State(100, 100, 0, 600), Left, Top, Right, Bottom, MinWidth, MinHeight));
        Assert.Null(WindowPlacementStore.Sanitize(State(100, 100, 800, -1), Left, Top, Right, Bottom, MinWidth, MinHeight));
    }

    [Fact]
    public void Sanitize_PreservesMaximizedFlagWhileClampingNormalRect()
    {
        var result = WindowPlacementStore.Sanitize(State(100, 100, 200, 200, maximized: true), Left, Top, Right, Bottom, MinWidth, MinHeight);

        AssertPlacement(result, 100, 100, MinWidth, MinHeight, maximized: true);
    }

    [Fact]
    public void ScaleDip_UsesDisplayDpi()
    {
        Assert.Equal(420, WindowPlacementStore.ScaleDip(420, 96));
        Assert.Equal(630, WindowPlacementStore.ScaleDip(420, 144));
        Assert.Equal(600, WindowPlacementStore.ScaleDip(600, 0));
    }

    [Fact]
    public void StateDocument_RoundTripsWindowPlacement()
    {
        string path = Path.Combine(Path.GetTempPath(), "toplaprgb-window-test-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var doc = new LightingStateDocument
            {
                Global = new GlobalLightingState
                {
                    WakeFadeSeconds = 0,
                    Window = State(120, 80, 900, 640, maximized: true),
                },
            };
            HotkeyConfigJson.WriteStateFile(path, doc, null);
            var loaded = HotkeyConfigJson.ReadStateDocument(path);
            Assert.NotNull(loaded.Global.Window);
            AssertPlacement(loaded.Global.Window, 120, 80, 900, 640, maximized: true);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
