using System.Text.Json;
using TopLapRgb.Core;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class LayoutTemplateTests
{
    private const float Gap = 0.005f;

    private static LayoutTemplate Template(string keysJson, string zonesJson = """[{ "id": 0, "name": "main" }, { "id": 1, "name": "function" }]""", string gap = "0.005") => LayoutTemplate.FromJson($$"""
        {
          "format": "toplaprgb.layout-template",
          "version": 1,
          "id": "test-tpl",
          "name": "Test Template",
          "category": "keyboard",
          "gap": {{gap}},
          "zones": {{zonesJson}},
          "keys": {{keysJson}}
        }
        """);

    private static string Definition(string body)
    {
        string tail = body.Length == 0 ? "" : ",\n  " + body;
        return $$"""
            {
              "format": "toplaprgb.layout",
              "version": 2,
              "id": "test-layout",
              "name": "Test Layout",
              "category": "keyboard",
              "template": "test-tpl"{{tail}}
            }
            """;
    }

    [Fact]
    public void Template_NormalizesUUnitsByBoundingBoxAndGap()
    {
        string templateText = """
            {
              "format": "toplaprgb.layout-template", "version": 1, "id": "test-tpl", "name": "Base",
              "zones": [{ "id": 0, "name": "main" }, { "id": 1, "name": "function" }],
              "keys": [
                { "id": "A", "label": "A", "x": -1, "y": -0.5, "w": 1, "h": 1, "zone": 0 },
                { "id": "B", "x": 1, "y": 0.5, "w": 2, "h": 1.5, "zone": 1 }
              ]
            }
            """;
        var template = LayoutTemplate.FromJson(templateText);
        Assert.Equal(2, template.Keys.Length);
        Assert.Equal("B", template.Keys[1].Label);

        var layout = KeyboardLayout.FromDefinitionJson(Definition(""), _ => templateText);
        Assert.Equal(1f, layout.Width);
        Assert.Equal(0.625f, layout.Height, 5);
        Assert.Equal(1.6f, layout.AspectRatio, 4);
        Assert.Equal("test-layout", layout.Id);
        Assert.Equal(2, layout.Leds.Length);

        // 包围盒平移后 A 位于 (0..1, 0..1)u，B 位于 (2..4, 1..2.5)u，总宽 4u、总高 2.5u
        // X/Width 相对画布宽度，Y/Height 相对画布高度
        float height = layout.Height;
        var a = layout.Leds[0];
        Assert.Equal("A", a.Id);
        Assert.Equal(0.12375f, a.X, 5);
        Assert.Equal(0.12375f / height, a.Y, 5);
        Assert.Equal(0.2475f, a.Width, 5);
        Assert.Equal(0.2475f / height, a.Height, 5);
        Assert.Equal(0, a.Zone);

        var b = layout.Leds[1];
        Assert.Equal("B", b.Id);
        Assert.Equal(0.75125f, b.X, 5);
        Assert.Equal(0.43875f / height, b.Y, 5);
        Assert.Equal(0.4975f, b.Width, 5);
        Assert.Equal(0.3725f / height, b.Height, 5);
        Assert.Equal(1, b.Zone);
        Assert.Equal(1, b.Index);
    }

    [Fact]
    public void Template_SingleKeyAndCustomGap()
    {
        var single = KeyboardLayout.FromDefinitionJson(Definition(""), _ => $$"""
            {
              "format": "toplaprgb.layout-template", "version": 1, "id": "test-tpl", "name": "One",
              "keys": [{ "id": "Only", "x": 0, "y": 0, "w": 1, "h": 1, "zone": 0 }]
            }
            """);
        Assert.Equal(1f, single.Width);
        Assert.Equal(1f, single.Height, 5);
        Assert.Equal(1f, single.AspectRatio, 5);
        Assert.Equal(0.5f, single.Leds[0].X, 5);
        Assert.Equal(1f, single.Leds[0].Width, 5);
        Assert.Equal(1f, single.Leds[0].Height, 5);
        Assert.Equal(4, single.Zones.Length);

        var gapLayout = KeyboardLayout.FromDefinitionJson(Definition(""), _ => $$"""
            {
              "format": "toplaprgb.layout-template", "version": 1, "id": "test-tpl", "name": "Gapped", "gap": 0.02,
              "keys": [
                { "id": "A", "x": 0, "y": 0, "w": 1, "h": 1, "zone": 0 },
                { "id": "B", "x": 1, "y": 0, "w": 1, "h": 1, "zone": 1 }
              ]
            }
            """);
        Assert.Equal(0.49f, gapLayout.Leds[0].Width, 5);
        Assert.Equal(0.245f, gapLayout.Leds[0].X, 5);
        Assert.Equal(0.755f, gapLayout.Leds[1].X, 5);
        Assert.Equal(0.49f, gapLayout.Leds[1].Width, 5);
    }

    [Fact]
    public void Template_RejectsInvalidDefinitions()
    {
        var empty = Assert.Throws<InvalidDataException>(() => Template("[]"));
        Assert.Contains("非空", empty.Message);

        var missing = Assert.Throws<InvalidDataException>(() => LayoutTemplate.FromJson("""
            { "format": "toplaprgb.layout-template", "version": 1, "id": "x", "name": "X" }
            """));
        Assert.Contains("keys", missing.Message);

        var duplicate = Assert.Throws<InvalidDataException>(() => Template("""
            [{ "id": "A", "x": 0, "y": 0, "w": 1, "h": 1 }, { "id": "a", "x": 1, "y": 0, "w": 1, "h": 1 }]
            """));
        Assert.Contains("id 重复", duplicate.Message);

        var badSize = Assert.Throws<InvalidDataException>(() => Template("""
            [{ "id": "A", "x": 0, "y": 0, "w": 0, "h": 1 }]
            """));
        Assert.Contains("宽高必须为正数", badSize.Message);

        var badFormat = Assert.Throws<InvalidDataException>(() => LayoutTemplate.FromJson("""
            { "format": "something", "version": 1, "id": "x", "keys": [{ "id": "A", "x": 0, "y": 0, "w": 1, "h": 1 }] }
            """));
        Assert.Contains("格式", badFormat.Message);

        var badVersion = Assert.Throws<InvalidDataException>(() => LayoutTemplate.FromJson("""
            { "format": "toplaprgb.layout-template", "version": 9, "id": "x", "keys": [{ "id": "A", "x": 0, "y": 0, "w": 1, "h": 1 }] }
            """));
        Assert.Contains("版本", badVersion.Message);

        var badGap = Assert.Throws<InvalidDataException>(() => Template("""
            [{ "id": "A", "x": 0, "y": 0, "w": 1, "h": 1 }]
            """, gap: "0.9"));
        Assert.Contains("gap", badGap.Message);

        var tooBigGap = Assert.Throws<InvalidDataException>(() => KeyboardLayout.FromDefinitionJson(Definition(""), _ => $$"""
            {
              "format": "toplaprgb.layout-template", "version": 1, "id": "test-tpl", "name": "G", "gap": 0.49,
              "keys": [
                { "id": "A", "x": 0, "y": 0, "w": 0.01, "h": 1, "zone": 0 },
                { "id": "B", "x": 0.01, "y": 0, "w": 1, "h": 1, "zone": 0 }
              ]
            }
            """));
        Assert.Contains("gap 过大", tooBigGap.Message);
    }

    [Fact]
    public void Overrides_MergeAddRemoveMoveResizeRename()
    {
        string templateJson = """
            {
              "format": "toplaprgb.layout-template", "version": 1, "id": "test-tpl", "name": "Base",
              "zones": [{ "id": 0, "name": "main" }, { "id": 1, "name": "function" }],
              "keys": [
                { "id": "A", "label": "A", "x": 0, "y": 0, "w": 1, "h": 1, "zone": 0 },
                { "id": "B", "label": "B", "x": 1, "y": 0, "w": 1, "h": 1, "zone": 0 },
                { "id": "C", "label": "C", "x": 2, "y": 0, "w": 1, "h": 1, "zone": 0 }
              ]
            }
            """;
        string json = Definition("""
            "overrides": {
              "remove": ["B"],
              "rename": [{ "from": "A", "to": "Alpha", "label": "A!", "zone": 1 }],
              "move": [{ "id": "C", "x": 4, "y": 1 }],
              "resize": [{ "id": "C", "w": 2, "h": 2 }],
              "add": [{ "id": "D", "label": "D", "x": 0, "y": 2, "w": 2, "h": 1, "zone": 1 }]
            }
            """);
        var layout = KeyboardLayout.FromDefinitionJson(json, _ => templateJson);

        Assert.Equal(["Alpha", "C", "D"], layout.Leds.Select(l => l.Id).ToArray());
        Assert.Equal([0, 1, 2], layout.Leds.Select(l => l.Index).ToArray());
        Assert.Equal("A!", layout.Leds[0].Label);
        Assert.Equal(1, layout.Leds[0].Zone);
        Assert.Equal("D", layout.Leds[2].Label);
        Assert.Equal(1, layout.Leds[2].Zone);

        // 合并后包围盒：宽 6u（C 位于 4..6），高 3u（D 位于 2..3）
        float h = layout.Height;
        Assert.Equal(0.5f, h, 5);
        Assert.Equal(1 / 6f - Gap / 2, layout.Leds[0].Width, 5);
        Assert.Equal(layout.Leds[0].Width / 2, layout.Leds[0].X, 5);
        Assert.Equal(5 / 6f + Gap / 4, layout.Leds[1].X, 5);
        Assert.Equal(2 / 6f - Gap / 2, layout.Leds[1].Width, 5);
        Assert.Equal((1 / 6f + Gap / 2 + (1 / 3f - Gap / 2) / 2) / h, layout.Leds[1].Y, 5);
        Assert.Equal((1 / 3f - Gap / 2) / h, layout.Leds[1].Height, 5);
        Assert.Equal(1 / 6f - Gap / 4, layout.Leds[2].X, 5);
        Assert.Equal(1 / 3f - Gap / 2, layout.Leds[2].Width, 5);
        Assert.Equal((1 / 6f - Gap / 2) / h, layout.Leds[2].Height, 5);
    }

    [Fact]
    public void Overrides_RejectInvalidTargetsAndValues()
    {
        string templateJson = """
            {
              "format": "toplaprgb.layout-template", "version": 1, "id": "test-tpl", "name": "Base",
              "zones": [{ "id": 0, "name": "main" }],
              "keys": [
                { "id": "A", "x": 0, "y": 0, "w": 1, "h": 1, "zone": 0 },
                { "id": "B", "x": 1, "y": 0, "w": 1, "h": 1, "zone": 0 }
              ]
            }
            """;
        InvalidDataException Fail(string overrides) =>
            Assert.Throws<InvalidDataException>(() => KeyboardLayout.FromDefinitionJson(Definition($"\"overrides\": {overrides}"), _ => templateJson));

        Assert.Contains("不存在的按键：Ghost", Fail("""{ "remove": ["Ghost"] }""").Message);
        Assert.Contains("不存在的按键：Ghost", Fail("""{ "move": [{ "id": "Ghost", "x": 1 }] }""").Message);
        Assert.Contains("不存在的按键：Ghost", Fail("""{ "resize": [{ "id": "Ghost", "w": 2 }] }""").Message);
        Assert.Contains("不存在的按键：Ghost", Fail("""{ "rename": [{ "from": "Ghost", "to": "C" }] }""").Message);
        Assert.Contains("未指定", Fail("""{ "move": [{ "id": "A" }] }""").Message);
        Assert.Contains("未指定", Fail("""{ "resize": [{ "id": "A" }] }""").Message);
        Assert.Contains("未指定", Fail("""{ "rename": [{ "from": "A" }] }""").Message);
        Assert.Contains("已存在：A", Fail("""{ "add": [{ "id": "A", "x": 2, "y": 0, "w": 1, "h": 1 }] }""").Message);
        Assert.Contains("宽高必须为正数", Fail("""{ "add": [{ "id": "C", "x": 2, "y": 0, "w": -1, "h": 1 }] }""").Message);
        Assert.Contains("宽高必须为正数", Fail("""{ "resize": [{ "id": "A", "w": 0 }] }""").Message);
        Assert.Contains("已存在：B", Fail("""{ "rename": [{ "from": "A", "to": "B" }] }""").Message);
        Assert.Contains("zone 无效", Fail("""{ "add": [{ "id": "C", "x": 2, "y": 0, "w": 1, "h": 1, "zone": 5 }] }""").Message);
        Assert.Contains("未知字段", Fail("""{ "mirror": [] }""").Message);
        Assert.Contains("必须是数组", Fail("""{ "remove": "A" }""").Message);

        var missingTemplate = Assert.Throws<InvalidDataException>(() =>
            KeyboardLayout.FromDefinitionJson(Definition(""), _ => null));
        Assert.Contains("引用的模板不存在：test-tpl", missingTemplate.Message);

        var mismatch = Assert.Throws<InvalidDataException>(() =>
            KeyboardLayout.FromDefinitionJson(Definition(""), _ => """{ "format": "toplaprgb.layout-template", "version": 1, "id": "other", "keys": [{ "id": "A", "x": 0, "y": 0, "w": 1, "h": 1 }] }"""));
        Assert.Contains("模板 id 不一致", mismatch.Message);

        var badVersion = Assert.Throws<InvalidDataException>(() =>
            KeyboardLayout.FromDefinitionJson("""{ "format": "toplaprgb.layout", "version": 1, "id": "x", "name": "X", "template": "test-tpl" }""", _ => templateJson));
        Assert.Contains("版本", badVersion.Message);

        var mixed = Assert.Throws<InvalidDataException>(() =>
            KeyboardLayout.FromDefinitionJson("""
                {
                  "format": "toplaprgb.layout", "version": 2, "id": "x", "name": "X", "template": "test-tpl",
                  "leds": [{ "index": 0, "id": "A", "x": 0, "y": 0, "width": 1, "height": 1 }]
                }
                """, _ => templateJson));
        Assert.Contains("二选一", mixed.Message);

        var direct = Assert.Throws<InvalidDataException>(() => KeyboardLayout.FromJson(jsonWithTemplateRef()));
        Assert.Contains("FromDefinitionJson", direct.Message);
    }

    private static string jsonWithTemplateRef() => """
        { "format": "toplaprgb.layout", "version": 2, "id": "x", "name": "X", "template": "test-tpl" }
        """;

    private static string templateJson() => """
        {
          "format": "toplaprgb.layout-template", "version": 1, "id": "test-tpl", "name": "Base",
          "zones": [{ "id": 0, "name": "main" }, { "id": 1, "name": "function" }],
          "keys": [
            { "id": "A", "label": "A", "x": 0, "y": 0, "w": 1, "h": 1, "zone": 0 },
            { "id": "B", "label": "B", "x": 1, "y": 0, "w": 1, "h": 1, "zone": 1 }
          ]
        }
        """;

    [Fact]
    public void MigratedLayouts_MatchBaselineGeometryAndOrder()
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(TestLayouts.FindLayoutFile("generic-ansi-104.json"))!)!;
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "tests", "TopLapRgb.Tests", "Fixtures", "layout-baseline.json")));
        var limits = new Dictionary<string, float>
        {
            ["generic-ansi-104"] = 0.0001f,
            ["generic-ansi-87"] = 0.0001f,
            ["langtu-t98"] = 0.0001f,
            ["tongfang-ansi-101"] = 0.0005f,
            ["tongfang-gm5-ansi-85"] = 0.0005f,
            ["rk-r98-ansi"] = 0.004f,
        };
        Assert.Equal(6, limits.Count);
        foreach (var (id, limit) in limits)
        {
            KeyboardLayout layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile(id + ".json"));
            JsonElement baseline = document.RootElement.GetProperty(id);
            JsonElement keys = baseline.GetProperty("keys");
            Assert.Equal(keys.GetArrayLength(), layout.Leds.Length);
            Assert.Equal(1f, layout.Width);

            double maxCenterDev = 0, maxSizeDev = 0;
            int expectedIndex = 0;
            foreach (JsonElement key in keys.EnumerateArray())
            {
                LedPoint led = layout.Leds[expectedIndex];
                Assert.Equal(expectedIndex, led.Index);
                Assert.Equal(key.GetProperty("id").GetString(), led.Id);
                Assert.Equal(key.GetProperty("label").GetString(), led.Label);
                Assert.Equal(key.GetProperty("zone").GetInt32(), led.Zone);
                double cx = key.GetProperty("cx").GetDouble();
                double cy = key.GetProperty("cy").GetDouble();
                double w = key.GetProperty("w").GetDouble();
                double h = key.GetProperty("h").GetDouble();
                maxCenterDev = Math.Max(maxCenterDev, Math.Max(Math.Abs(led.X - cx), Math.Abs(led.Y * layout.Height - cy)));
                maxSizeDev = Math.Max(maxSizeDev, Math.Max(Math.Abs(led.Width - w), Math.Abs(led.Height * layout.Height - h)));
                expectedIndex++;
            }
            Assert.True(maxCenterDev <= limit, $"{id} 中心点最大偏差 {maxCenterDev:0.######} 超过容差 {limit}");
            Assert.True(maxSizeDev <= limit * 4, $"{id} 键帽尺寸最大偏差 {maxSizeDev:0.######} 超过容差");
            Assert.True(Math.Abs(layout.Height - baseline.GetProperty("height").GetDouble()) <= limit,
                $"{id} 画布高度偏差 {layout.Height} vs {baseline.GetProperty("height").GetDouble()}");
        }
    }

    [Fact]
    public void DevicesDirectory_MergesMultipleVendorFilesAndMatches()
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(TestLayouts.FindLayoutFile("generic-ansi-104.json"))!)!;
        string devicesDir = Path.Combine(root, "devices");
        string[] files = Directory.GetFiles(devicesDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            Assert.Equal("toplaprgb.devices", doc.RootElement.GetProperty("format").GetString());
            Assert.True(doc.RootElement.TryGetProperty("vendor", out _));
            Assert.True(doc.RootElement.TryGetProperty("devices", out _));
        }
        string[] jsons = files.Select(File.ReadAllText).ToArray();
        bool Exists(string name) => File.Exists(TestLayouts.FindLayoutFile(name + ".json"));

        Assert.Equal("tongfang-ansi-101", DeviceLayoutMap.ResolveProfile(jsons, 0x048D, 0x600B, 0xFF03,
            "MECHREVO CANGLONG Series-X6xR55xY", null, Exists, 1));
        Assert.Equal("tongfang-gm5-ansi-85", DeviceLayoutMap.ResolveProfile(jsons, 0x048D, 0x6006, 0xFF03,
            "Intel Corporation LAPKC71F", null, Exists, 1));
        Assert.Null(DeviceLayoutMap.ResolveProfile(jsons, 0x048D, 0x6006, 0xFF03,
            "MECHREVO CANGLONG Series-X6xR55xY", null, Exists, 1));
        Assert.Null(DeviceLayoutMap.ResolveProfile(jsons, 0x258A, 0x0143, 0xFF00, null, null, Exists, 0));

        const string other = """{ "devices": [{ "vid": "258A", "pid": "0143", "usage_page": "FF00", "profile": "rk-r98-ansi", "status": "verified" }] }""";
        string[] merged = [other, .. jsons];
        Assert.Equal("rk-r98-ansi", DeviceLayoutMap.ResolveProfile(merged, 0x258A, 0x0143, 0xFF00, null, null, Exists, 0));
    }
}
