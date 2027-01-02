using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using TopLapRgb.Core;
using TopLapRgb.Drivers;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Tests;

public sealed class DeviceCompatibilityTests
{
    [Fact]
    public void DeviceLayoutMap_ResolvesProfileByDmiBoardAndSkipsMissingLayout()
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(TestLayouts.FindLayoutFile("generic-ansi-104.json"))!)!;
        string[] jsons = Directory.GetFiles(Path.Combine(root, "devices"), "*.json")
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Select(File.ReadAllText).ToArray();
        bool HasLayout(string name) => File.Exists(TestLayouts.FindLayoutFile(name + ".json"));

        Assert.Equal("tongfang-ansi-101", DeviceLayoutMap.ResolveProfile(jsons, "MECHREVO CANGLONG Series-X6xR55xY", HasLayout));
        Assert.Equal("tongfang-ansi-101", DeviceLayoutMap.ResolveProfile(jsons, "MECHREVO YAOSHI Series-X6AR55xY", HasLayout));
        Assert.Equal("tongfang-ansi-101", DeviceLayoutMap.ResolveProfile(jsons, "MECHREVO CANGLONG Series-X6FR55xx", HasLayout));
        Assert.Equal("tongfang-ansi-101", DeviceLayoutMap.ResolveProfile(jsons, "MECHREVO ANYTHING Series-X6TEST", HasLayout));
        Assert.Equal("tongfang-gm5-ansi-85", DeviceLayoutMap.ResolveProfile(jsons, "Intel Corporation LAPKC71F", HasLayout));
        Assert.Null(DeviceLayoutMap.ResolveProfile(jsons, "MECHREVO UMI PRO3", HasLayout));
        Assert.Null(DeviceLayoutMap.ResolveProfile(jsons, "Intel Corporation UMI PRO3", HasLayout));
        Assert.Null(DeviceLayoutMap.ResolveProfile(jsons, "OTHER BOARD", HasLayout));
        Assert.Null(DeviceLayoutMap.ResolveProfile(jsons, null, HasLayout));
        Assert.Null(DeviceLayoutMap.ResolveProfile(jsons, "Intel Corporation LAPKC71F", _ => false));
        Assert.Null(DeviceLayoutMap.ResolveProfile("not json", "Intel Corporation LAPKC71F", HasLayout));
    }

    [Fact]
    public void DeviceLayoutMap_UnconstrainedEntryRequiresDeviceIdentity()
    {
        const string json = """
        {
          "version": 1,
          "devices": [
            { "vid": "38A6", "pid": "291A", "usage_page": "FF00", "interface_number": 2, "profile": "aula-win60se-split.json", "status": "experimental" }
          ]
        }
        """;
        Assert.Null(DeviceLayoutMap.ResolveProfile(json, "MECHREVO UMI PRO3", _ => true));
        Assert.Null(DeviceLayoutMap.ResolveProfile(json, null, _ => true));
        Assert.Equal("aula-win60se-split.json", DeviceLayoutMap.ResolveProfile(json, 0x38A6, 0x291A, 0xFF00,
            null, null, _ => true, 2));
        Assert.Equal("aula-win60se-split.json", DeviceLayoutMap.ResolveProfile(json, 0x38A6, 0x291A, 0xFF00,
            "MECHREVO UMI PRO3", null, _ => true, 2));
        Assert.Null(DeviceLayoutMap.ResolveProfile(json, 0x38A6, 0x291A, 0xFF00,
            null, null, _ => true, 1));
    }

    [Fact]
    public void DeviceLayoutMap_MissingInterfaceNumberIsWildcard()
    {
        const string json = """
        {
          "version": 1,
          "devices": [
            { "vid": "048D", "pid": "6006", "usage_page": "FF03", "dmi_board": "Board A", "profile": "wildcard-iface.json", "status": "experimental" },
            { "vid": "048D", "pid": "6006", "usage_page": "FF03", "interface_number": 2, "dmi_board": "Board B", "profile": "explicit-iface.json", "status": "experimental" }
          ]
        }
        """;
        Assert.Equal("wildcard-iface.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x6006, 0xFF03,
            "Board A", null, null, 1));
        Assert.Equal("explicit-iface.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x6006, 0xFF03,
            "Board B", null, null, 2));
        Assert.Null(DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x6006, 0xFF03,
            "Board B", null, null, 1));
    }

    [Fact]
    public void DeviceLayoutMap_WildcardPriorityBiosPrefixUsageScopeAndDefault()
    {
        const string json = """
        {
          "version": 1,
          "devices": [
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "profile": "fallback.json", "status": "experimental" },
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "dmi_boards": ["MECHREVO * Series-X6*"], "profile": "wild-long.json", "status": "experimental" },
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "dmi_boards": ["MECHREVO *X6*"], "profile": "wild-short.json", "status": "experimental" },
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "bios_prefixes": ["N.1."], "profile": "bios.json", "status": "experimental" },
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "dmi_board": "MECHREVO CANGLONG Series-X6xR55xY", "profile": "exact.json", "status": "experimental" },
            { "vid": "048D", "pid": "600B", "usage_page": "FF12", "interface_number": 0, "dmi_boards": ["MECHREVO * Series-X6*"], "profile": "wrong-page.json", "status": "experimental" }
          ]
        }
        """;
        Assert.True(DeviceLayoutMap.WildcardMatch("MECHREVO * Series-X6*", "MECHREVO CANGLONG Series-X6xR55xY"));
        Assert.True(DeviceLayoutMap.WildcardMatch("mechrevo * series-x6*", "MECHREVO YAOSHI Series-X6AR55xY"));
        Assert.False(DeviceLayoutMap.WildcardMatch("MECHREVO * Series-X7*", "MECHREVO CANGLONG Series-X6xR55xY"));

        // 精确主板优先于通配与 BIOS
        Assert.Equal("exact.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x600B, 0xFF03,
            "MECHREVO CANGLONG Series-X6xR55xY", "N.1.07", _ => true));
        // 通配按字面量长度优先，且限定在同一 (vid, pid, usage_page)
        Assert.Equal("wild-long.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x600B, 0xFF03,
            "MECHREVO CANGLONG Series-X6FR55xx", "M.0", _ => true));
        // 不匹配主板时 BIOS 前缀兜底
        Assert.Equal("bios.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x600B, 0xFF03,
            "OTHER BOARD", "N.1.07", _ => true));
        // 缺失/不匹配 DMI 时默认 profile 兜底
        Assert.Equal("fallback.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x600B, 0xFF03,
            null, null, _ => true));
        Assert.Equal("fallback.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x600B, 0xFF03,
            "OTHER BOARD", "M.0", _ => true));
        // 跨 usage_page 隔离
        Assert.Equal("wrong-page.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x600B, 0xFF12,
            "MECHREVO CANGLONG Series-X6xR55xY", "N.1.07", _ => true));
        // 布局缺失时跳过该条继续回退
        Assert.Equal("wild-short.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x600B, 0xFF03,
            "MECHREVO CANGLONG Series-X6FR55xx", "N.1.07", name => name is not ("wild-long.json" or "exact.json")));
    }

    [Fact]
    public void AllLayouts_HaveUniqueLedIds()
    {
        string layoutsDir = Path.GetDirectoryName(TestLayouts.FindLayoutFile("generic-ansi-104.json"))!;
        foreach (string file in Directory.GetFiles(layoutsDir, "*.json"))
        {
            var layout = KeyboardLayout.LoadFile(file);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var led in layout.Leds)
                Assert.True(ids.Add(led.Id), $"{layout.Id} 重复 Led.Id：{led.Id}");
        }
    }

    [Fact]
    public void TongfangProfiles_NonMirrorKeysMapToUniqueOffsets()
    {
        string layoutsDir = Path.GetDirectoryName(TestLayouts.FindLayoutFile("generic-ansi-104.json"))!;
        foreach (string file in Directory.GetFiles(layoutsDir, "*.json"))
        {
            var layout = KeyboardLayout.LoadFile(file);
            var profile = TongfangKeyMap.ForLayout(layout);
            Assert.Equal(layout.Mirrors.Count, profile.Mirrors.Count);
            foreach (var (source, targets) in layout.Mirrors)
                Assert.Equal(targets, profile.MirrorOffsets(source).ToArray());
            var used = new Dictionary<int, string>();
            foreach (var led in layout.Leds)
            {
                if (profile.IsUnlit(led.Id) || !profile.TryGetOffset(led.Id, out int offset)) continue;
                if (profile.IsMirrorTarget(offset)) continue;
                Assert.False(used.TryGetValue(offset, out string? existing),
                    $"{layout.Id} 槽位冲突 offset={offset}: {existing} / {led.Id}");
                used[offset] = led.Id;
            }
        }
    }

    [Fact]
    public void TongfangProfile_AppliesOverridesMirrorsAndUnlit()
    {
        const string json = """
        {
          "id": "override-test",
          "name": "Override Test",
          "category": "keyboard",
          "width": 1.0,
          "height": 0.25,
          "coordOrigin": "topLeft",
          "zones": [{ "id": 0, "name": "main" }],
          "mirrors": { "5": [29, 53], "341": 317 },
          "slot_overrides": { "A": 333 },
          "unlit": ["B"],
          "leds": [
            { "index": 0, "id": "A", "label": "A", "x": 0.0, "y": 0.0, "width": 0.2, "height": 0.2, "zone": 0 },
            { "index": 1, "id": "B", "label": "B", "x": 0.25, "y": 0.0, "width": 0.2, "height": 0.2, "zone": 0 },
            { "index": 2, "id": "C", "label": "C", "x": 0.5, "y": 0.0, "width": 0.2, "height": 0.2, "zone": 0 }
          ]
        }
        """;
        var layout = KeyboardLayout.FromJson(json);
        var profile = TongfangKeyMap.ForLayout(layout);
        Assert.True(profile.TryGetOffset("A", out int a));
        Assert.Equal(333, a);
        Assert.True(profile.TryGetOffset("C", out int c));
        Assert.Equal(125, c);
        Assert.False(profile.TryGetOffset("B", out _));
        Assert.True(profile.IsUnlit("B"));
        Assert.Equal([29, 53], profile.MirrorOffsets(5).ToArray());
        Assert.Equal([317], profile.MirrorOffsets(341).ToArray());
        Assert.True(profile.IsMirrorTarget(53));
    }

    [Fact]
    public void TongfangGm5Layout_UsesOneToManyMirrorsAndStaysOnNucX15()
    {
        var layout = KeyboardLayout.LoadFile(TestLayouts.FindLayoutFile("tongfang-gm5-ansi-85.json"));
        var profile = TongfangKeyMap.ForLayout(layout);
        Assert.Equal([29, 53], profile.MirrorOffsets(5).ToArray());
        Assert.Equal([321], profile.MirrorOffsets(345).ToArray());
        Assert.Equal([29, 53, 321], profile.Mirrors.Values.SelectMany(t => t).OrderBy(v => v).ToArray());

        var encoder = new TongfangFrameEncoder(layout);
        var pixels = new LinearRgba[layout.Leds.Length];
        int shiftL = Array.FindIndex(layout.Leds, l => l.Id == "ShiftL");
        Assert.True(shiftL >= 0);
        pixels[shiftL] = LinearRgba.FromRgb(new RgbColor(255, 0, 0, 255));
        var frame = new byte[TongfangIds.FrameSize];
        Assert.True(encoder.EncodePerKey(pixels, frame) >= 85);
        foreach (int offset in new[] { 5, 29, 53 })
            Assert.True(frame[offset] > 0 && frame[offset + 1] == 0 && frame[offset + 2] == 0, $"offset={offset}");
    }

    [Fact]
    public void LayoutJson_ValidatesFullLayoutAndRejectsPatchJson()
    {
        Exception error = Assert.Throws<InvalidDataException>(() => KeyboardLayout.FromJson(
            """{"layout_id":"mini","slot_overrides":{"A":1},"mirrors":{"5":[29,53]}}"""));
        Assert.Contains("补丁 JSON", error.Message);
        Assert.Contains("完整布局", error.Message);

        error = Assert.Throws<InvalidDataException>(() => KeyboardLayout.FromJson(
            """{"id":"mini","name":"Mini","width":1,"height":1,"leds":[]}"""));
        Assert.Contains("leds", error.Message);

        error = Assert.Throws<InvalidDataException>(() => KeyboardLayout.FromJson("{not json"));
        Assert.Contains("语法错误", error.Message);

        error = Assert.Throws<InvalidDataException>(() => KeyboardLayout.FromJson(
            """{"id":"mini","name":"Mini","width":1,"height":1,"leds":[{"index":0,"id":"A","x":0,"y":0,"width":0.1,"height":0.1},{"index":1,"id":"A","x":0.2,"y":0,"width":0.1,"height":0.1}]}"""));
        Assert.Contains("id 重复", error.Message);

        error = Assert.ThrowsAny<JsonException>(() => KeyboardLayout.FromJson(
            """{"id":"mini","name":"Mini","width":1,"height":1,"mirrors":{"5":null},"leds":[{"index":0,"id":"A","x":0,"y":0,"width":0.1,"height":0.1}]}"""));
        Assert.Contains("mirrors", error.Message);
    }

    [Fact]
    public void DevicesJson_ReferencedProfilesExist()
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(TestLayouts.FindLayoutFile("generic-ansi-104.json"))!)!;
        string[] files = Directory.GetFiles(Path.Combine(root, "devices"), "*.json");
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var entry in document.RootElement.GetProperty("devices").EnumerateArray())
            {
                string profile = entry.GetProperty("profile").GetString()!;
                string fileName = Path.GetFileName(profile.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? profile : profile + ".json");
                Assert.True(File.Exists(TestLayouts.FindLayoutFile(fileName)), $"devices 引用的 profile 不存在：{profile}");
            }
        }
    }

    [Fact]
    public void DeviceLayoutMap_FiltersByInterfaceNumberWhenProvided()
    {
        const string json = """
        {
          "devices": [
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "profile": "iface1.json" },
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 2, "profile": "iface2.json" }
          ]
        }
        """;
        Assert.Equal("iface1.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x600B, 0xFF03, null, null, _ => true, 1));
        Assert.Equal("iface2.json", DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x600B, 0xFF03, null, null, _ => true, 2));
        Assert.Null(DeviceLayoutMap.ResolveProfile(json, 0x048D, 0x600B, 0xFF03, null, null, _ => true, 3));
    }

    [Fact]
    public void DeviceKeyFormat_RejectsNonCanonicalRepresentations()
    {
        Assert.True(HidDeviceKeyFormat.TryParse("hid:048D:600B:FF03:1",
            out ushort vid, out ushort pid, out ushort page, out int iface));
        Assert.Equal((0x048D, 0x600B, 0xFF03, 1), (vid, pid, page, iface));
        Assert.False(HidDeviceKeyFormat.TryParse("hid:048d:600B:FF03:1", out _, out _, out _, out _));
        Assert.False(HidDeviceKeyFormat.TryParse(" hid:048D:600B:FF03:1", out _, out _, out _, out _));
        Assert.False(HidDeviceKeyFormat.TryParse("hid:048D:600B:FF03:+1", out _, out _, out _, out _));
    }

    [Fact]
    public void RestoreStore_NewFormatRoundTripAndClear()
    {
        using var scope = new TempMarkerScope();
        Directory.CreateDirectory(scope.StoreDirectory);
        var store = new TongfangRestoreMarkerStore();
        const string key = "hid:048D:600B:FF03:1";
        var written = new DeviceRestoreSnapshot(key, TongfangRestoreMarkerStore.DriverId, "{\"effectCode\":3}", 2);

        Assert.True(store.Write(written));
        Assert.True(store.TryRead(key, out var read));
        Assert.Equal(written, read);
        Assert.False(store.TryRead("hid:048D:600B:FF03:2", out _));

        Assert.True(store.Clear(key));
        Assert.Empty(Directory.GetFiles(scope.StoreDirectory, "restore-*.json"));
        Assert.False(store.TryRead(key, out var afterClear));
        Assert.Null(afterClear);
    }

    [Fact]
    public void LeaseProvider_UnsupportedKey_FailsWithoutLease()
    {
        var provider = new TongfangDeviceLeaseProvider("TopLapRgb.Test." + Guid.NewGuid().ToString("N"));

        var wrongVendor = provider.TryAcquire(new DeviceKey("hid:1234:600B:FF03:1"), TimeSpan.FromMilliseconds(30));
        Assert.False(wrongVendor.Succeeded);
        Assert.Null(wrongVendor.Lease);
        Assert.NotEmpty(wrongVendor.Detail);

        var auxiliary = provider.TryAcquire(new DeviceKey("hid:048D:7002:FF03:1"), TimeSpan.FromMilliseconds(30));
        Assert.False(auxiliary.Succeeded);
        Assert.Null(auxiliary.Lease);

        var malformed = provider.TryAcquire(new DeviceKey("not-a-device-key"), TimeSpan.FromMilliseconds(30));
        Assert.False(malformed.Succeeded);
        Assert.Null(malformed.Lease);

        var legacy = provider.TryAcquire(new DeviceKey("TopLapRgb.Tongfang.Keyboard"), TimeSpan.FromMilliseconds(30));
        Assert.False(legacy.Succeeded);
        Assert.Null(legacy.Lease);
    }

    [Fact]
    public void LeaseProvider_SupportedKey_ReturnsDisposableLease()
    {
        var provider = new TongfangDeviceLeaseProvider("TopLapRgb.Test." + Guid.NewGuid().ToString("N"));
        var key = new DeviceKey("hid:048D:600B:FF03:1");

        var result = provider.TryAcquire(key, TimeSpan.FromMilliseconds(300));

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Lease);
        var lease = result.Lease!;
        Assert.Equal(key, lease.Key);
        Assert.True(lease.IsHeld);
        lease.Dispose();
        Assert.False(lease.IsHeld);
        lease.Dispose();

        var again = provider.TryAcquire(key, TimeSpan.FromMilliseconds(300));
        Assert.True(again.Succeeded);
        again.Lease!.Dispose();
        Assert.False(again.Lease.IsHeld);
    }

    [Fact]
    public void LeaseProvider_DistinctDeviceKeys_AcquireIndependently()
    {
        var provider = new TongfangDeviceLeaseProvider("TopLapRgb.Test." + Guid.NewGuid().ToString("N"));
        var first = provider.TryAcquire(new DeviceKey("hid:048D:600B:FF03:1"), TimeSpan.FromMilliseconds(300));
        var second = provider.TryAcquire(new DeviceKey("hid:048D:600B:FF03:2"), TimeSpan.FromMilliseconds(300));
        try
        {
            Assert.True(first.Succeeded);
            Assert.True(second.Succeeded);
            Assert.NotNull(first.Lease);
            Assert.NotNull(second.Lease);
            Assert.Equal("hid:048D:600B:FF03:1", first.Lease!.Key.Value);
            Assert.Equal("hid:048D:600B:FF03:2", second.Lease!.Key.Value);
        }
        finally
        {
            first.Lease?.Dispose();
            second.Lease?.Dispose();
        }
    }

    [Fact]
    public void HidChannel_WhenWriteUnreclaimed_IsAbandonedAndRejectsOpenAndWrite()
    {
        var native = new FakeHidNative
        {
            WriteFileResult = false, WriteFileError = 997,
            WaitDelay = true, CancelResult = false, CancelError = 5,
        };
        using var channel = new HidChannel(TongfangTestData.Descriptor(pid: 0x6003), native,
            new SafeFileHandle((IntPtr)0x1234, ownsHandle: false));

        Assert.False(channel.IsAbandoned);
        Assert.False(channel.Write(new byte[65]));
        Assert.True(channel.IsAbandoned);

        int writes = native.WritesIssued;
        Assert.False(channel.Open());
        Assert.False(channel.Write(new byte[65]));
        Assert.Equal(writes, native.WritesIssued);
        Assert.True(channel.IsAbandoned);
    }
}
