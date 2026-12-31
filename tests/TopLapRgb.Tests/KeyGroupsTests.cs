using TopLapRgb.Core;
using TopLapRgb.Core.Effects;
using TopLapRgb.Host;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class KeyGroupsTests
{
    private static int IndexOf(KeyboardLayout layout, string id)
    {
        for (int i = 0; i < layout.Leds.Length; i++)
            if (string.Equals(layout.Leds[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i;
        throw new KeyNotFoundException(id);
    }

    private static KeyboardLayout Ansi87() => KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("generic-ansi-87.json"));

    private static StaticZoneEffect Configured(Dictionary<string, string> parameters, KeyGroupSet? groups)
    {
        var effect = new StaticZoneEffect();
        effect.Configure(new ParamReader(effect.Schema, parameters));
        effect.AttachKeyGroups(groups);
        return effect;
    }

    [Fact]
    public void Resolve_BuiltInGroups_FollowLayoutZones()
    {
        var layout = TestLayouts.Generic();
        var groups = KeyGroupSet.Resolve(layout, null);

        var ids = groups.Groups.Select(g => g.Id).ToArray();
        Assert.Equal(KeyGroupRules.BuiltInIds, ids);
        Assert.All(groups.Groups, g => Assert.True(g.IsBuiltIn));
        foreach (var group in groups.Groups)
        {
            int zone = Array.IndexOf(KeyGroupRules.BuiltInIds, group.Id);
            Assert.NotEmpty(group.Indices);
            Assert.All(group.Indices, i => Assert.Equal(zone, layout.Leds[i].Zone));
            Assert.Equal(group.Indices.Length, group.Count);
            Assert.Equal(group.Indices.Length, group.Mask.SelectedCount);
        }
        Assert.Equal(layout.Leds.Length, groups.Groups.Sum(g => g.Count));

        var small = KeyGroupSet.Resolve(Ansi87(), null);
        Assert.Equal(["main", "function", "arrows"], small.Groups.Select(g => g.Id).ToArray());
        Assert.Null(small.Find("numpad"));
    }

    [Fact]
    public void Resolve_CustomGroups_MapSemanticIdsAcrossLayouts()
    {
        var custom = new[]
        {
            new KeyGroup { Id = "typing", Name = "打字区", KeyIds = ["q", "W", "E", "F1", "Q", "NotAKey"] },
        };
        var full = KeyGroupSet.Resolve(TestLayouts.Generic(), custom);
        var typing = full.Find("typing");
        Assert.NotNull(typing);
        Assert.False(typing!.IsBuiltIn);
        Assert.Equal("打字区", typing.Name);
        int[] expected = new[]
        {
            IndexOf(TestLayouts.Generic(), "Q"), IndexOf(TestLayouts.Generic(), "W"),
            IndexOf(TestLayouts.Generic(), "E"), IndexOf(TestLayouts.Generic(), "F1"),
        }.OrderBy(i => i).ToArray();
        Assert.Equal(expected, typing.Indices);
        Assert.True(typing.Mask.Contains(expected[0]));

        var small = KeyGroupSet.Resolve(Ansi87(), custom);
        var smallTyping = small.Find("typing");
        Assert.NotNull(smallTyping);
        int[] expectedSmall = new[] { "Q", "W", "E", "F1" }.Select(id => IndexOf(Ansi87(), id)).OrderBy(i => i).ToArray();
        Assert.Equal(expectedSmall, smallTyping!.Indices);

        var numpadOnly = KeyGroupSet.Resolve(Ansi87(), [new KeyGroup { Id = "num", Name = "Num", KeyIds = ["Num0", "Num1"] }]);
        var num = numpadOnly.Find("num");
        Assert.NotNull(num);
        Assert.Empty(num!.Indices);
        Assert.Equal(0, num.Count);
    }

    [Fact]
    public void Resolve_MissingIdsOrNullLayout_DoesNotThrow()
    {
        var custom = new[]
        {
            new KeyGroup { Id = "legacy", Name = "Legacy", KeyIds = ["A", "B"] },
            new KeyGroup { Id = "empty", Name = "Empty", KeyIds = [] },
            new KeyGroup { Id = "", Name = "  ", KeyIds = ["C"] },
            null!,
        };
        var tiny = TestLayouts.Tiny();
        var resolved = KeyGroupSet.Resolve(tiny, custom);
        var legacy = resolved.Find("legacy");
        Assert.NotNull(legacy);
        Assert.Empty(legacy!.Indices);
        Assert.Null(resolved.Find("empty"));

        var noLayout = KeyGroupSet.Resolve(null, custom);
        Assert.NotNull(noLayout.Find("legacy"));
        Assert.Empty(noLayout.Find("legacy")!.Indices);
        Assert.Same(KeyGroupSet.Empty, KeyGroupSet.Resolve(null, null));
        Assert.False(KeyGroupSet.Empty.TryGet("main", out _));
    }

    [Fact]
    public void Rules_Normalize_SanitizesBoundaries()
    {
        Assert.Empty(KeyGroupRules.Normalize(null));

        var raw = new List<KeyGroup>
        {
            new() { Id = "a1", Name = "  ", KeyIds = ["Q"] },
            new() { Id = "a2", Name = "WASD", KeyIds = [] },
            new() { Id = "a3", Name = "  WASD ", KeyIds = [" W ", "w", "", "A"] },
            new() { Id = "a3", Name = "WASD", KeyIds = ["S"] },
            new() { Id = "main", Name = "Main!", KeyIds = ["Esc"] },
            new() { Id = "bad id!", Name = "BadId", KeyIds = ["F1"] },
            null!,
        };
        var normalized = KeyGroupRules.Normalize(raw);

        Assert.Equal(4, normalized.Count);
        Assert.Equal("WASD", normalized[0].Name);
        Assert.Equal(["W", "A"], normalized[0].KeyIds);
        Assert.True(KeyGroupRules.IsValidCustomId(normalized[0].Id));
        Assert.Equal("WASD (2)", normalized[1].Name);
        Assert.NotEqual(normalized[0].Id, normalized[1].Id);
        Assert.Equal("Main!", normalized[2].Name);
        Assert.True(KeyGroupRules.IsValidCustomId(normalized[2].Id));
        Assert.Equal("BadId", normalized[3].Name);
        Assert.True(KeyGroupRules.IsValidCustomId(normalized[3].Id));
        Assert.All(normalized, g => Assert.NotEqual("main", g.Id, StringComparer.OrdinalIgnoreCase));

        var many = Enumerable.Range(0, KeyGroupRules.MaxGroups + 5)
            .Select(i => new KeyGroup { Id = $"g{i}", Name = $"G{i}", KeyIds = ["Q"] }).ToList();
        Assert.Equal(KeyGroupRules.MaxGroups, KeyGroupRules.Normalize(many).Count);

        Assert.False(KeyGroupRules.IsValidCustomId("main"));
        Assert.False(KeyGroupRules.IsValidCustomId("has space"));
        Assert.False(KeyGroupRules.IsValidCustomId(new string('x', 65)));
        Assert.True(KeyGroupRules.IsValidCustomId("kg_1-a"));
        Assert.True(KeyGroupRules.IsValidGroupId("function"));
    }

    [Fact]
    public void StaticZone_GroupColors_OverrideZonesAndKeepLegacyFallback()
    {
        var layout = TestLayouts.Generic();
        var leds = layout.Leds;
        var groups = KeyGroupSet.Resolve(layout, [new KeyGroup { Id = "wasd", Name = "WASD", KeyIds = ["W", "A", "S", "D"] }]);
        int w = IndexOf(layout, "W");
        int esc = IndexOf(layout, "Esc");
        int num0 = IndexOf(layout, "Num0");

        RgbColor ZoneColor(int index, params RgbColor[] pal)
        {
            int zone = leds[index].Zone;
            return zone < 0 ? new RgbColor(0, 0, 0, 255) : pal[((zone % pal.Length) + pal.Length) % pal.Length];
        }

        var red = new RgbColor(255, 0, 0, 255);
        var green = new RgbColor(0, 255, 0, 255);
        var blue = new RgbColor(0, 0, 255, 255);
        var yellow = new RgbColor(255, 255, 0, 255);
        const string palette = "#ff0000,#00ff00,#0000ff,#ffff00";
        var legacy = Configured(new() { ["palette"] = palette, ["bgColor"] = "#000000" }, groups);
        var legacyFrame = new RgbColor[leds.Length];
        legacy.Render(legacyFrame, new EffectContext(0, 0, leds));
        Assert.Equal(ZoneColor(w, red, green, blue, yellow), legacyFrame[w]);
        Assert.Equal(ZoneColor(esc, red, green, blue, yellow), legacyFrame[esc]);
        Assert.Equal(ZoneColor(num0, red, green, blue, yellow), legacyFrame[num0]);

        var effect = Configured(new()
        {
            ["palette"] = palette,
            ["bgColor"] = "#000000",
            ["groupColors"] = "wasd=#0000ff; wasd=#00ffff; bogus=#ffffff; bad id=#ff0000; unknown=#123456; =#abcdef; nope",
        }, groups);
        var frame = new RgbColor[leds.Length];
        effect.Render(frame, new EffectContext(0, 0, leds));
        foreach (string key in new[] { "W", "A", "S", "D" })
            Assert.Equal(new RgbColor(0, 255, 255, 255), frame[IndexOf(layout, key)]);
        Assert.Equal(ZoneColor(esc, red, green, blue, yellow), frame[esc]);
        Assert.Equal(ZoneColor(num0, red, green, blue, yellow), frame[num0]);

        var builtIn = Configured(new()
        {
            ["palette"] = palette,
            ["bgColor"] = "#000000",
            ["groupColors"] = "function=#112233;arrows=#445566",
        }, groups);
        var builtFrame = new RgbColor[leds.Length];
        builtIn.Render(builtFrame, new EffectContext(0, 0, leds));
        Assert.Equal(new RgbColor(0x11, 0x22, 0x33, 255), builtFrame[esc]);
        Assert.Equal(new RgbColor(0x44, 0x55, 0x66, 255), builtFrame[IndexOf(layout, "Left")]);
        Assert.Equal(ZoneColor(w, red, green, blue, yellow), builtFrame[w]);
    }

    [Fact]
    public void Engine_AppliesKeyGroupsAndGroupColoringWithLayerMask()
    {
        var layout = TestLayouts.Generic();
        int w = IndexOf(layout, "W");
        int esc = IndexOf(layout, "Esc");
        var state = new LightingState
        {
            Brightness = 1,
            KeyGroups = [new KeyGroup { Id = "wasd", Name = "WASD", KeyIds = ["W", "A", "S", "D"] }],
            Layers =
            [
                new LayerState { Id = "base", Effect = StaticSolidEffect.EffectId, Params = new() { ["color"] = "#000000" } },
                new LayerState
                {
                    Id = "zone", Effect = StaticZoneEffect.EffectId,
                    Params = new() { ["groupColors"] = "wasd=#ff0000" },
                    Mask = [w],
                },
            ],
        };
        var harness = RenderHarness.Create(state, layout);
        var frame = harness.FrameAt(0.05);
        Assert.NotNull(harness.Engine.KeyGroups.Find("wasd"));
        Assert.True(harness.Engine.KeyGroups.Find("wasd")!.Mask.Contains(w));
        Assert.Equal(new RgbColor(255, 0, 0, 255), frame[w]);
        Assert.Equal(new RgbColor(0, 0, 0, 255), frame[esc]);
    }

    [Fact]
    public void Host_StateDocument_RoundTripsKeyGroupsAndDefaultsEmpty()
    {
        string dir = Path.Combine(Path.GetTempPath(), "toplaprgb-keygroups-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var document = new LightingStateDocument
            {
                Global = new GlobalLightingState
                {
                    IdleTimeoutSeconds = 30,
                    KeyGroups = [new KeyGroup { Id = "wasd", Name = "WASD", KeyIds = ["W", "A", "S", "D"] }],
                },
            };
            string path = Path.Combine(dir, "state.json");
            File.WriteAllText(path, HotkeyConfigJson.SerializeStateDocument(document, null));
            Assert.Contains("keyGroups", File.ReadAllText(path));

            var loaded = HotkeyConfigJson.ReadStateDocument(path);
            Assert.Single(loaded.Global.KeyGroups);
            Assert.Equal("wasd", loaded.Global.KeyGroups[0].Id);
            Assert.Equal("WASD", loaded.Global.KeyGroups[0].Name);
            Assert.Equal(["W", "A", "S", "D"], loaded.Global.KeyGroups[0].KeyIds);

            string legacyPath = Path.Combine(dir, "legacy.json");
            File.WriteAllText(legacyPath,
                "{\"version\":2,\"global\":{\"lifecycle\":\"Active\"},\"devices\":{}}");
            var legacy = HotkeyConfigJson.ReadStateDocument(legacyPath);
            Assert.Empty(legacy.Global.KeyGroups);

            var messy = new GlobalLightingState
            {
                KeyGroups =
                [
                    new KeyGroup { Id = "main", Name = "重复", KeyIds = ["Q", "q"] },
                    new KeyGroup { Id = "bad id", Name = "重复", KeyIds = ["W"] },
                    new KeyGroup { Id = "gone", Name = "", KeyIds = ["E"] },
                ],
            };
            var normalized = LightingStateNormalizer.NormalizeGlobal(messy);
            Assert.Equal(2, normalized.KeyGroups.Count);
            Assert.Equal(["Q"], normalized.KeyGroups[0].KeyIds);
            Assert.Equal("重复", normalized.KeyGroups[0].Name);
            Assert.Equal("重复 (2)", normalized.KeyGroups[1].Name);
            Assert.Equal(["W"], normalized.KeyGroups[1].KeyIds);
            Assert.True(KeyGroupRules.IsValidCustomId(normalized.KeyGroups[0].Id));
            Assert.True(KeyGroupRules.IsValidCustomId(normalized.KeyGroups[1].Id));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static bool IsRed(RgbColor c) => c.R > 40 && c.R > c.G * 3 && c.R > c.B * 3;

    private static LightingState ZoneReactiveState(params KeyGroup[] groups) => new()
    {
        Brightness = 1,
        KeyGroups = [.. groups],
        Layers =
        [
            new LayerState
            {
                Id = "zone", Effect = ReactiveZoneEffect.EffectId,
                Params = new() { ["mode"] = "zone", ["colorMode"] = "single", ["color"] = "#ff0000", ["decaySpeed"] = "1.0" },
            },
        ],
    };

    [Fact]
    public void ReactiveZone_CustomGroup_LightsGroupAndFallsBackToBuiltinZone()
    {
        var layout = TestLayouts.Generic();
        int w = IndexOf(layout, "W");
        int a = IndexOf(layout, "A");
        int s = IndexOf(layout, "S");
        int d = IndexOf(layout, "D");
        int esc = IndexOf(layout, "Esc");
        int f1 = IndexOf(layout, "F1");
        var wasd = new KeyGroup { Id = "wasd", Name = "WASD", KeyIds = ["W", "A", "S", "D"] };

        var groupHarness = RenderHarness.Create(ZoneReactiveState(wasd), layout);
        groupHarness.Engine.Trigger(w, 0.0);
        var groupFrame = groupHarness.FrameAt(0.2);
        foreach (int idx in new[] { w, a, s, d }) Assert.True(IsRed(groupFrame[idx]));
        Assert.False(IsRed(groupFrame[esc]));
        Assert.False(IsRed(groupFrame[f1]));

        var fallbackHarness = RenderHarness.Create(ZoneReactiveState(wasd), layout);
        fallbackHarness.Engine.Trigger(esc, 0.0);
        var fallbackFrame = fallbackHarness.FrameAt(0.2);
        Assert.True(IsRed(fallbackFrame[esc]));
        Assert.True(IsRed(fallbackFrame[f1]));
        Assert.False(IsRed(fallbackFrame[w]));
    }

    [Fact]
    public void ReactiveZone_OverlappingGroups_FirstDefinedGroupWins()
    {
        var layout = TestLayouts.Generic();
        int w = IndexOf(layout, "W");
        int a = IndexOf(layout, "A");
        int s = IndexOf(layout, "S");
        var g1 = new KeyGroup { Id = "g1", Name = "G1", KeyIds = ["W", "A"] };
        var g2 = new KeyGroup { Id = "g2", Name = "G2", KeyIds = ["A", "S"] };

        var firstHarness = RenderHarness.Create(ZoneReactiveState(g1, g2), layout);
        firstHarness.Engine.Trigger(a, 0.0);
        var firstFrame = firstHarness.FrameAt(0.2);
        Assert.True(IsRed(firstFrame[w]));
        Assert.True(IsRed(firstFrame[a]));
        Assert.False(IsRed(firstFrame[s]));

        var secondHarness = RenderHarness.Create(ZoneReactiveState(g1, g2), layout);
        secondHarness.Engine.Trigger(s, 0.0);
        var secondFrame = secondHarness.FrameAt(0.2);
        Assert.True(IsRed(secondFrame[a]));
        Assert.True(IsRed(secondFrame[s]));
        Assert.False(IsRed(secondFrame[w]));
    }
}
