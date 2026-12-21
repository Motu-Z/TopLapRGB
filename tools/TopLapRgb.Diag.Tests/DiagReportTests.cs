using TopLapRgb.Diag;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Drivers.Tongfang.Hid;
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
        var registry = DeviceRegistry.Load(Path.Combine(root, "devices.json"));
        Assert.True(registry.Configured, registry.Error);
        Assert.Equal(2, registry.Devices.Count);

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
