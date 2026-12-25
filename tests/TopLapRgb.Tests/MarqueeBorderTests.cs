using System.Reflection;
using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using Xunit;

namespace TopLapRgb.Tests;

public class MarqueeBorderTests
{
    private const float Tol = 0.005f;

    private static float[] BorderRing(LedPoint[] leds, MarqueeEffect? effect = null)
    {
        effect ??= new MarqueeEffect();
        effect.Configure(new ParamReader(effect.Schema, new Dictionary<string, string> { ["style"] = "border" }));
        effect.AttachLayout(leds, leds.Length);
        var frame = new RgbColor[leds.Length];
        effect.Render(frame, new EffectContext(0, 0, leds));
        return (float[])typeof(MarqueeEffect).GetField("_ring", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(effect)!;
    }

    private static bool UnblockedBelow(LedPoint[] leds, int i)
    {
        var a = leds[i];
        float aB = a.Y + a.Height * 0.5f, aL = a.X - a.Width * 0.5f, aR = a.X + a.Width * 0.5f;
        foreach (var b in leds)
        {
            if (b.Index == a.Index) continue;
            if (b.Y - b.Height * 0.5f < aB - Tol) continue;
            float bL = b.X - b.Width * 0.5f, bR = b.X + b.Width * 0.5f;
            if (MathF.Min(aR, bR) - MathF.Max(aL, bL) > Tol) return false;
        }
        return true;
    }

    private static void AssertRingInvariants(LedPoint[] leds, float[] ring)
    {
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        foreach (var l in leds)
        {
            minX = MathF.Min(minX, l.X - l.Width * 0.5f);
            maxX = MathF.Max(maxX, l.X + l.Width * 0.5f);
            minY = MathF.Min(minY, l.Y - l.Height * 0.5f);
            maxY = MathF.Max(maxY, l.Y + l.Height * 0.5f);
        }

        var seen = new HashSet<float>();
        for (int i = 0; i < leds.Length; i++)
        {
            if (ring[i] < 0f) continue;
            Assert.True(seen.Add(ring[i]), $"duplicate ring slot on key {leds[i].Id}");
            var l = leds[i];
            bool top = l.Y - l.Height * 0.5f <= minY + Tol;
            bool bottom = l.Y + l.Height * 0.5f >= maxY - Tol;
            bool left = l.X - l.Width * 0.5f <= minX + Tol;
            bool right = l.X + l.Width * 0.5f >= maxX - Tol;
            Assert.True(top || bottom || left || right || UnblockedBelow(leds, i),
                $"ring key {l.Id} is not on the outer boundary");
        }

        for (int i = 0; i < leds.Length; i++)
        {
            bool inner = leds[i].X - leds[i].Width * 0.5f > minX + Tol
                && leds[i].X + leds[i].Width * 0.5f < maxX - Tol;
            if (inner && UnblockedBelow(leds, i)) Assert.True(ring[i] >= 0f, $"bottom key {leds[i].Id} missing from ring");
        }
    }

    [Fact]
    public void BorderRing_KeysAreUniqueAndOnOuterBoundary()
    {
        foreach (var name in new[] { "generic-ansi-104.json", "generic-ansi-87.json", "tongfang-ansi-101.json", "tongfang-gm5-ansi-85.json" })
        {
            var layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile(name));
            var ring = BorderRing(layout.Leds);
            AssertRingInvariants(layout.Leds, ring);
        }
    }

    [Fact]
    public void BorderRing_TallNumpadKeysDoNotPullInnerKeysIntoRightEdge()
    {
        var layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("tongfang-ansi-101.json"));
        var ring = BorderRing(layout.Leds);
        var right = layout.Leds.Where(l => l.X + l.Width * 0.5f >= layout.Leds.Max(k => k.X + k.Width * 0.5f) - Tol).Select(l => l.Id).ToHashSet();
        foreach (var key in layout.Leds)
        {
            bool touchesRight = right.Contains(key.Id);
            bool touchesOuter = key.Y - key.Height * 0.5f <= layout.Leds.Min(k => k.Y - k.Height * 0.5f) + Tol
                || key.X - key.Width * 0.5f <= layout.Leds.Min(k => k.X - k.Width * 0.5f) + Tol
                || UnblockedBelow(layout.Leds, key.Index);
            if (!touchesRight && !touchesOuter) Assert.True(ring[key.Index] < 0f, $"inner key {key.Id} leaked into ring");
        }
        // 方向键下凸：↓ 单独在最底端，仍须在环上
        int down = Array.FindIndex(layout.Leds, l => l.Id == "Down");
        Assert.True(down >= 0 && ring[down] >= 0f, "Down arrow missing from bottom edge");
    }

    [Fact]
    public void BorderRing_RecomputesWhenLayoutGeometryChangesWithSameKeyCount()
    {
        const string a = """
        {"id":"a","name":"A","unitsW":4,"unitsH":2,"rows":[
          {"y":0,"keys":[{"label":"A","x":0},{"label":"B","x":1},{"label":"C","x":2},{"label":"D","x":3}]},
          {"y":1,"keys":[{"label":"E","x":0},{"label":"F","x":1},{"label":"G","x":2},{"label":"H","x":3}]}
        ]}
        """;
        const string b = """
        {"id":"b","name":"B","unitsW":2,"unitsH":4,"rows":[
          {"y":0,"keys":[{"label":"A","x":0},{"label":"B","x":1}]},
          {"y":1,"keys":[{"label":"C","x":0},{"label":"D","x":1}]},
          {"y":2,"keys":[{"label":"E","x":0},{"label":"F","x":1}]},
          {"y":3,"keys":[{"label":"G","x":0},{"label":"H","x":1}]}
        ]}
        """;
        var la = KeyboardLayout.FromJson(a);
        var lb = KeyboardLayout.FromJson(b);
        Assert.Equal(la.Leds.Length, lb.Leds.Length);

        var effect = new MarqueeEffect();
        var ra = BorderRing(la.Leds, effect);
        Assert.Equal(ra, BorderRing(la.Leds, effect)); // 缓存命中
        var rb = BorderRing(lb.Leds, effect);
        Assert.NotEqual(ra, rb);
        AssertRingInvariants(la.Leds, ra);
        AssertRingInvariants(lb.Leds, rb);
    }

    [Fact]
    public void BorderRender_AfterAttachLayoutOutputsBorderFrame()
    {
        var layout = TestLayouts.Generic();
        var effect = new MarqueeEffect();
        effect.Configure(new ParamReader(effect.Schema, new Dictionary<string, string>
        {
            ["style"] = "border", ["trail"] = "3", ["color"] = "#ffffff",
        }));
        effect.AttachLayout(layout.Leds, layout.Id.GetHashCode(StringComparison.Ordinal));
        var f1 = new RgbColor[layout.Leds.Length];
        var f2 = new RgbColor[layout.Leds.Length];
        effect.Render(f1, new EffectContext(0.05, 1f / 15f, layout.Leds));
        effect.Render(f2, new EffectContext(0.6, 1f / 15f, layout.Leds));
        Assert.Contains(f1, c => c.R > 0 || c.G > 0 || c.B > 0);
        Assert.NotEqual(f1, f2);
    }
}
