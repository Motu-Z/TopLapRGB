using TopLapRgb.Core;
using TopLapRgb.Drivers.Langtu;
using TopLapRgb.Drivers.Tongfang;
using Xunit;

namespace TopLapRgb.Tests;

public class KeyOverrideTests
{
    [Fact]
    public void Store_RoundTripsPerDeviceAndClears()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-overrides-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new KeyOverrideStore(dir);
            var first = new DeviceKey("hid:048D:600B:12:0");
            var second = new DeviceKey("hid:048D:6005:12:0");

            store.Save(first, new Dictionary<string, int> { ["Esc"] = 25, ["A"] = 61 });
            Assert.Equal(2, store.Load(first).Count);
            Assert.Equal(25, store.Load(first)["Esc"]);
            Assert.Empty(store.Load(second));

            string fileName = Path.GetFileName(store.GetPath(first));
            Assert.EndsWith(".json", fileName);
            Assert.DoesNotContain(':', fileName);

            Assert.True(store.Clear(first));
            Assert.Empty(store.Load(first));
            Assert.False(store.Clear(first));

            File.WriteAllText(store.GetPath(first), "{broken");
            Assert.Empty(store.Load(first));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TongfangKeyMap_AndEncoder_ApplyOverridesImmediately()
    {
        var layout = TestLayouts.Generic();
        Assert.Equal(21, TongfangKeyMap.BuildKeyMap(layout)["Esc"]);

        var overrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Esc"] = 509 };
        Assert.Equal(509, TongfangKeyMap.BuildKeyMap(layout, overrides)["Esc"]);

        var encoder = new TongfangFrameEncoder(layout);
        var pixels = new LinearRgba[layout.Leds.Length];
        int escIndex = layout.Leds.First(l => l.Id == "Esc").Index;
        pixels[escIndex] = new LinearRgba(1f, 0f, 0f, 1f);
        var frame = new byte[512];
        encoder.EncodePerKey(pixels, frame);
        Assert.True(frame[21] > 0);
        Assert.Equal(0, frame[509]);

        encoder.ReloadKeyOverrides(overrides);
        Array.Clear(frame);
        encoder.EncodePerKey(pixels, frame);
        Assert.True(frame[509] > 0);
        Assert.Equal(0, frame[21]);
    }

    [Fact]
    public void DriverOverrideSanitizers_RejectMisalignedAndOutOfRangeOffsets()
    {
        var tongfang = TongfangKeyMap.SanitizeOverrides(new Dictionary<string, int>
        {
            ["Esc"] = 22,
            ["A"] = 513,
            ["B"] = -1,
            ["C"] = 61,
        });
        Assert.Single(tongfang);
        Assert.Equal(61, tongfang["C"]);

        var langtu = LangtuKeyMap.SanitizeOverrides(new Dictionary<string, int>
        {
            ["Esc"] = 1,
            ["A"] = 312,
            ["B"] = -3,
            ["C"] = 6,
        });
        Assert.Single(langtu);
        Assert.Equal(6, langtu["C"]);

        var layout = TestLayouts.Generic();
        Assert.Equal(57, TongfangKeyMap.BuildKeyMap(layout, new Dictionary<string, int> { ["A"] = 22 })["A"]);
        Assert.Equal(45, LangtuKeyMap.BuildKeyMap(layout, new Dictionary<string, int> { ["Esc"] = 1 })["Esc"]);
    }
}
