using TopLapRgb.Diag;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace TopLapRgb.Diag.Tests;

public class DiagReportTests
{
    private sealed class MissingEcReader : IEcByteReader
    {
        public bool TryReadByte(int address, out byte value)
        {
            value = 0;
            return false;
        }
    }

    [Fact]
    public void NonTongfangDevice_ReportsGenericResultWithoutTongfangText()
    {
        string root = FindRoot();
        var descriptors = new[]
        {
            new HidDeviceDescriptor(0x046D, 0xC52B, 0x0001, 0x0006, 0, 8, 0,
                @"\\?\hid#vid_046d&pid_c52b&mi_00#7&1a2b3c4d&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}"),
        };
        var dmi = new DmiInfo("BoardMaker", "BoardModel", "SystemMaker", "SystemModel", "BoardMaker BoardModel", null);

        var report = Program.BuildReport(root, LayoutInspector.DefaultLayoutName, descriptors, 1894, dmi, new MissingEcReader());
        string json = Program.SerializeJson(report);

        Assert.Null(report.MatchedDriver);
        Assert.Equal("other", Assert.Single(report.Devices).Group);
        Assert.Equal(1, report.HidCounts.Other);
        Assert.Equal(0, report.HidCounts.Candidates);
        Assert.Null(report.Probe.Driver);
        Assert.False(report.Probe.Found);
        Assert.Equal(LayoutInspector.DefaultLayoutName, report.Layout.RequestedName);
        Assert.True(report.Layout.Loaded);
        Assert.DoesNotContain("同方候选", json);
        Assert.DoesNotContain("TongfangKeyMap", json);
        Assert.Contains("\"matched_driver\": null", json);
        Assert.Contains("\"driver\": null", json);
        Assert.Contains("\"candidates\": 0", json);
        Assert.Contains("\"group\": \"other\"", json);
    }

    [Fact]
    public void DeviceRegistry_MatchesCanglongByDmiBoardsAndRejectsMissingDmi()
    {
        string root = FindRoot();
        var registry = DeviceRegistry.Load(Path.Combine(root, "devices"));
        Assert.True(registry.Configured, registry.Error);
        Assert.Equal(3, registry.Devices.Count);

        var aulaDesc = new HidDeviceDescriptor(0x38A6, 0x291A, 0xFF00, 0x0001, 2, 65, 0,
            @"\\?\hid#vid_38a6&pid_291a&mi_02#7&0000&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        var aulaMatch = registry.Match(aulaDesc, "MECHREVO CANGLONG Series-X6xR55xY");
        Assert.NotNull(aulaMatch);
        Assert.Equal("aula-win60se-split", aulaMatch!.Profile);
        Assert.Equal(DeviceRegistry.StatusVerified, aulaMatch.Status);
        Assert.Equal("aula-win60se-split", registry.Match(aulaDesc, null)?.Profile);

        var canglongDesc = new HidDeviceDescriptor(0x048D, 0x600B, 0xFF03, 0x0001, 1, 65, 9,
            @"\?\hid#vid_048d&pid_600b&mi_01#7&0000&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        var canglongMatch = registry.Match(canglongDesc, "MECHREVO CANGLONG Series-X6xR55xY");
        Assert.NotNull(canglongMatch);
        Assert.Equal("tongfang-ansi-101", canglongMatch!.Profile);
        Assert.Equal(DeviceRegistry.StatusExperimental, canglongMatch.Status);
        Assert.Equal("tongfang-ansi-101", registry.Match(canglongDesc, "MECHREVO YAOSHI Series-X6AR55xY")?.Profile);
        Assert.Equal("tongfang-ansi-101", registry.Match(canglongDesc, "MECHREVO CANGLONG Series-X6FR55xx")?.Profile);

        // 带 dmi_boards 约束的条目在无 DMI 信息时不应误匹配
        Assert.Null(registry.Match(canglongDesc, null));
        Assert.Null(registry.Match(canglongDesc, "OTHER BOARD"));

        var nucDesc = new HidDeviceDescriptor(0x048D, 0x6006, 0xFF03, 0x0001, 1, 65, 9,
            @"\?\hid#vid_048d&pid_6006&mi_01#7&0000&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        var nucMatch = registry.Match(nucDesc, "Intel Corporation LAPKC71F");
        Assert.NotNull(nucMatch);
        Assert.Equal("tongfang-gm5-ansi-85", nucMatch!.Profile);
        Assert.Equal(DeviceRegistry.StatusExperimental, nucMatch.Status);
        Assert.Null(registry.Match(nucDesc, null));
        Assert.Null(registry.Match(nucDesc, "MECHREVO CANGLONG Series-X6xR55xY"));

        var ce00Desc = new HidDeviceDescriptor(0x048D, 0xCE00, 0xFF12, 0x0001, 0, 65, 9,
            @"\?\hid#vid_048d&pid_ce00&mi_00#7&0000&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        Assert.Null(registry.Match(ce00Desc, "MECHREVO CANGLONG Series-X6xR55xY"));
        Assert.Equal("tongfang-ansi-101", registry.Match(canglongDesc, "MECHREVO NEWMODEL Series-X6TEST")?.Profile);
    }

    [Fact]
    public void DeviceRegistry_PrioritizesProfileAndIsolatesUsagePage()
    {
        string path = Path.Combine(Path.GetTempPath(), "TopLapRgb-Diag-" + Guid.NewGuid().ToString("N") + ".json");
        const string json = """
        {
          "version": 1,
          "devices": [
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "profile": "fallback.json", "status": "experimental" },
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "dmi_boards": ["MECHREVO * X6*"], "profile": "wild-short.json", "status": "experimental" },
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "dmi_boards": ["MECHREVO * Series-X6*"], "profile": "wild-long.json", "status": "experimental" },
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "bios_prefixes": ["N.1."], "profile": "bios.json", "status": "experimental" },
            { "vid": "048D", "pid": "600B", "usage_page": "FF03", "interface_number": 1, "dmi_board": "MECHREVO CANGLONG Series-X6xR55xY", "profile": "exact.json", "status": "verified" },
            { "vid": "048D", "pid": "C193", "usage_page": "0059", "interface_number": 0, "profile": "legion-lamp.json", "status": "experimental" },
            { "vid": "048D", "pid": "CE00", "usage_page": "FF12", "interface_number": 0, "profile": "umi-fourzone.json", "status": "experimental" }
          ]
        }
        """;
        File.WriteAllText(path, json);
        try
        {
            var registry = DeviceRegistry.Load(path);
            Assert.True(registry.Configured, registry.Error);
            string desk1 = @"\\?\hid#vid_048d&pid_600b&mi_01#1";
            var boardDesc = new HidDeviceDescriptor(0x048D, 0x600B, 0xFF03, 0x0001, 1, 65, 9, desk1);

            Assert.Equal("exact.json", registry.Match(boardDesc, "MECHREVO CANGLONG Series-X6xR55xY", "N.1.07")?.Profile);
            Assert.Equal("wild-long.json", registry.Match(boardDesc, "MECHREVO CANGLONG Series-X6FR55xx", "M.0")?.Profile);
            Assert.Equal("bios.json", registry.Match(boardDesc, "OTHER BOARD", "N.1.07")?.Profile);
            Assert.Equal("fallback.json", registry.Match(boardDesc, null, null)?.Profile);
            Assert.Null(registry.Match(new HidDeviceDescriptor(0x048D, 0x600B, 0xFF12, 0x0001, 1, 65, 9, desk1), null, null));

            var lampDesc = new HidDeviceDescriptor(0x048D, 0xC193, 0x0059, 0x0001, 0, 65, 9, @"\\?\hid#vid_048d&pid_c193");
            var fourDesc = new HidDeviceDescriptor(0x048D, 0xCE00, 0xFF12, 0x0001, 0, 65, 9, @"\\?\hid#vid_048d&pid_ce00");
            Assert.Equal("legion-lamp.json", registry.Match(lampDesc, "LENOVO 83F5")?.Profile);
            Assert.Equal("umi-fourzone.json", registry.Match(fourDesc, "MECHREVO GM5TG0Y")?.Profile);
            Assert.Null(registry.Match(new HidDeviceDescriptor(0x048D, 0xC193, 0xFF12, 0x0001, 0, 65, 9, @"\\?\hid#vid_048d&pid_c193"), null, null));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Diag_ReportIncludesBiosVersionAndDistinctNotes()
    {
        string root = FindRoot();
        var descriptor = new HidDeviceDescriptor(0x046D, 0xC52B, 0x0001, 0x0006, 0, 8, 0,
            @"\\?\hid#vid_046d&pid_c52b&mi_00#7&1a2b3c4d&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        var dmi = new DmiInfo("BoardMaker", "BoardModel", "SystemMaker", "SystemModel", "BoardMaker BoardModel", null, "N.1.07");
        var report = Program.BuildReport(root, LayoutInspector.DefaultLayoutName, new[] { descriptor }, 1894, dmi, new MissingEcReader());
        string json = Program.SerializeJson(report);
        Assert.Contains("\"bios_version\": \"N.1.07\"", json);

        var lampDesc = new HidDeviceDescriptor(0x048D, 0xC193, 0x0059, 0x0001, 0, 65, 9, @"\\?\hid#vid_048d&pid_c193");
        var fourDesc = new HidDeviceDescriptor(0x048D, 0xCE00, 0xFF12, 0x0001, 0, 65, 9, @"\\?\hid#vid_048d&pid_ce00");
        var hook = DiagDriverHooks.Resolve([lampDesc, fourDesc]);
        Assert.Equal("HID LampArray（Windows 动态光效）", hook.DeviceNote(lampDesc, "other"));
        Assert.Equal("同方四分区 / 灯带通道", hook.DeviceNote(fourDesc, "candidate"));
    }

    [Fact]
    public void Diag_ReportSerializesBcdDeviceAndReadOnlyLampArrayDump()
    {
        string root = FindRoot();
        var lampDesc = new HidDeviceDescriptor(0x048D, 0xC193, 0x0059, 0x0001, 0, 65, 9,
            @"\\?\hid#vid_048d&pid_c193", 0x0003);
        var otherDesc = new HidDeviceDescriptor(0x046D, 0xC52B, 0x0001, 0x0006, 0, 8, 0,
            @"\\?\hid#vid_046d&pid_c52b", 0x0002);
        var dmi = new DmiInfo("BoardMaker", "BoardModel", "SystemMaker", "SystemModel", "BoardMaker BoardModel", null);
        int inspected = 0;
        HidDeviceDescriptor? inspectedDescriptor = null;
        LampArrayReport fake = new(
            new LampArrayReportLayout(
                [
                    new LampArrayReportEntry("array_attributes", "0x01", 23),
                    new LampArrayReportEntry("attributes_request", "0x02", 3),
                    new LampArrayReportEntry("attributes_response", "0x03", 29),
                    new LampArrayReportEntry("multi_update", "0x04", 51),
                    new LampArrayReportEntry("range_update", "0x05", 10),
                    new LampArrayReportEntry("control", "0x06", 2),
                ],
                8,
                [],
                ["0x07"]),
            new LampArrayAttributes(2, 310_000, 120_000, 20_000, 1, 5000),
            new LampArrayControlState(true),
            [
                new LampDescriptor(0, 1000, 2000, 3000, "0x00000001", 250, 255, 255, 255, 1, true, "0x0004"),
                new LampDescriptor(1, 1500, 2500, 3500, "0x00000006", 300, 1, 1, 1, 0, false, "0x0000"),
            ],
            new LampArraySummaryCounts(1, new Dictionary<string, int> { ["control"] = 1, ["accent"] = 1, ["branding"] = 1 }, 1));

        var report = Program.BuildReport(root, LayoutInspector.DefaultLayoutName, [otherDesc, lampDesc], 1894, dmi,
            new MissingEcReader(), lampArrayInspector: descriptor =>
            {
                inspected++;
                inspectedDescriptor = descriptor;
                return fake;
            });
        string json = Program.SerializeJson(report);

        Assert.Equal(1, inspected);
        Assert.Same(lampDesc, inspectedDescriptor);
        var other = Assert.Single(report.Devices, d => d.Pid == "C52B");
        Assert.Equal("0x0002", other.BcdDevice);
        Assert.Null(other.LampArray);
        var lamp = Assert.Single(report.Devices, d => d.Pid == "C193");
        Assert.Equal("0x0003", lamp.BcdDevice);
        Assert.Same(fake, lamp.LampArray);

        Assert.Contains("\"bcd_device\": \"0x0003\"", json);
        Assert.Contains("\"lamp_array\": null", json);
        Assert.Contains("\"report_id\": \"0x04\"", json);
        Assert.Contains("\"byte_length\": 51", json);
        Assert.Contains("\"max_multi_update_slots\": 8", json);
        Assert.Contains("\"unrecognized\"", json);
        Assert.Contains("\"0x07\"", json);
        Assert.Contains("\"lamp_count\": 2", json);
        Assert.Contains("\"bbox_width_um\": 310000", json);
        Assert.Contains("\"bbox_height_um\": 120000", json);
        Assert.Contains("\"bbox_depth_um\": 20000", json);
        Assert.Contains("\"lamp_array_kind\": 1", json);
        Assert.Contains("\"min_update_interval_us\": 5000", json);
        Assert.Contains("\"autonomous_mode\": true", json);
        Assert.Contains("\"lamp_id\": 0", json);
        Assert.Contains("\"x_um\": 1000", json);
        Assert.Contains("\"y_um\": 2000", json);
        Assert.Contains("\"z_um\": 3000", json);
        Assert.Contains("\"purposes\": \"0x00000001\"", json);
        Assert.Contains("\"update_latency_us\": 250", json);
        Assert.Contains("\"r_levels\": 255", json);
        Assert.Contains("\"g_levels\": 255", json);
        Assert.Contains("\"b_levels\": 255", json);
        Assert.Contains("\"i_levels\": 1", json);
        Assert.Contains("\"is_programmable\": false", json);
        Assert.Contains("\"input_binding\": \"0x0004\"", json);
        Assert.Contains("\"with_input_binding\": 1", json);
        Assert.Contains("\"non_programmable_count\": 1", json);
        Assert.Contains("\"control\": 1", json);
        Assert.Contains("\"accent\": 1", json);
        Assert.Contains("\"branding\": 1", json);
    }

    [Fact]
    public void LampArrayInspector_ParsesFeatureReportLengthsAndCapsLayout()
    {
        Assert.True(LampArrayInspector.Matches(new HidDeviceDescriptor(0x048D, 0xC193, 0x0059, 0x0001, 0, 65, 9, "x")));
        Assert.False(LampArrayInspector.Matches(new HidDeviceDescriptor(0x048D, 0xC197, 0xFF89, 0x0001, 0, 65, 9, "x")));
        Assert.Equal(72, System.Runtime.InteropServices.Marshal.SizeOf<LampArrayNative.HidpValueCaps>());

        byte[] descriptor =
        [
            0x85, 0x04, // Report ID 4
            0x75, 0x10, // Report Size 16
            0x95, 0x01, // Report Count 1
            0xB1, 0x02, // Feature
            0x75, 0x08, // Report Size 8
            0x95, 0x03, // Report Count 3
            0xB1, 0x02, // Feature
            0x85, 0x06, // Report ID 6
            0x75, 0x08, // Report Size 8
            0x95, 0x01, // Report Count 1
            0xB1, 0x02, // Feature
        ];
        var lengths = LampArrayInspector.ParseFeatureReportByteLengths(descriptor);
        Assert.Equal(6, lengths[0x04]);
        Assert.Equal(2, lengths[0x06]);
        Assert.Equal(2, lengths.Count);
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TopLapRGB.sln"))
                && Directory.Exists(Path.Combine(dir.FullName, "layouts")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("未找到仓库根目录");
    }
}
