using System.Reflection;
using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using Xunit;

namespace TopLapRgb.Tests;

public class EffectPolishTests
{
    private static bool Lit(RgbColor c) => c.R > 0 || c.G > 0 || c.B > 0;

    private static void Configure(LightEffect effect, Dictionary<string, string>? parameters = null) =>
        effect.Configure(new ParamReader(effect.Schema, parameters ?? new Dictionary<string, string>()));

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    [Fact]
    public void RainEffect_LitKeysUseOneColumnPerRow()
    {
        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        var effect = new RainEffect();
        Configure(effect, new()
        {
            ["style"] = "vertical",
            ["density"] = "0.2",
            ["trail"] = "0.25",
            ["speed"] = "0.45",
            ["bgColor"] = "#00000000",
        });
        effect.AttachLayout(leds, 0);
        var frame = new RgbColor[leds.Length];
        var keyCol = Field<int[]>(effect, "_keyCol");
        var colActive = Field<bool[]>(effect, "_colActive");
        int activeCount = 0;
        foreach (bool active in colActive) if (active) activeCount++;
        var rowCols = new HashSet<int>();
        bool anyLit = false;
        double time = 0;
        for (int step = 0; step < 30; step++)
        {
            time += 0.05;
            effect.Render(frame, new EffectContext(time, 0.05f, leds));
            for (int r = 0; r < leds[0].Rows; r++)
            {
                rowCols.Clear();
                for (int j = 0; j < leds.Length; j++)
                {
                    if (leds[j].Row != r || !Lit(frame[j])) continue;
                    int col = keyCol[j];
                    Assert.True(colActive[col], $"led {j} lit on inactive column {col}");
                    rowCols.Add(col);
                    anyLit = true;
                }
                Assert.True(rowCols.Count <= activeCount, $"row {r} lit {rowCols.Count} columns > {activeCount}");
            }
        }
        Assert.True(anyLit, "no key lit during the run");
    }

    [Fact]
    public void WaveEffect_DirectionChange_RecomputesWithoutReattach()
    {
        var leds = TestLayouts.Generic().Leds;
        var effect = new WaveEffect();
        var parameters = new Dictionary<string, string> { ["style"] = "linear", ["speed"] = "0.35" };
        Configure(effect, parameters);
        effect.AttachLayout(leds, 0);
        var first = new RgbColor[leds.Length];
        effect.Render(first, new EffectContext(0.7, 0.05f, leds));

        parameters["direction"] = "90";
        Configure(effect, parameters);
        var moved = new RgbColor[leds.Length];
        effect.Render(moved, new EffectContext(0.7, 0.05f, leds));
        Assert.NotEqual(first, moved);

        var fresh = new WaveEffect();
        Configure(fresh, parameters);
        fresh.AttachLayout(leds, 0);
        var expected = new RgbColor[leds.Length];
        fresh.Render(expected, new EffectContext(0.7, 0.05f, leds));
        Assert.Equal(expected, moved);
    }
}
