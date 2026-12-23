using KeySlotFinder;
using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;
using Xunit;

namespace KeySlotFinder.Tests;

public class KeySlotFinderTests
{
    [Fact]
    public void TryBlackoutBeforeHandBack_RetriesOnceAndReportsFailure()
    {
        int attempts = 0;
        string status = Program.TryBlackoutBeforeHandBack(() =>
        {
            attempts++;
            return false;
        });
        Assert.Equal(2, attempts);
        Assert.Equal(Program.ExitBlackoutFailed, status);

        int retryOkAttempts = 0;
        string okStatus = Program.TryBlackoutBeforeHandBack(() => ++retryOkAttempts >= 2);
        Assert.Equal(2, retryOkAttempts);
        Assert.Equal(Program.ExitBlackoutOk, okStatus);
    }

    [Fact]
    public void ClassifyFailureCode_ReturnsStableCodes()
    {
        Assert.Equal("no_admin", Program.ClassifyFailureCode("probe", "需要管理员权限"));
        Assert.Equal("device_busy", Program.ClassifyFailureCode("streaming", "设备被占用"));
        Assert.Equal("readback_fail", Program.ClassifyFailureCode("streaming", "0x88 回读失败"));
        Assert.Equal("handshake_fail", Program.ClassifyFailureCode("probe", "握手超时"));
        Assert.Equal("write_frame_fail", Program.ClassifyFailureCode("write_frame", "写入失败"));
        Assert.Equal("handback_fail", Program.ClassifyFailureCode("handback", "交还失败"));
    }

    [Fact]
    public void ParseArgs_RequiresExplicitMode()
    {
        Assert.NotNull(Program.ParseArgs([]).Error);
        Assert.NotNull(Program.ParseArgs(["--all", "--verify", "Enter"]).Error);
        Assert.Null(Program.ParseArgs(["--all"]).Error);
        Assert.Null(Program.ParseArgs(["--verify", "Enter"]).Error);
    }

    [Fact]
    public void ParseVerifyTargets_SupportsKeyNamesOffsetsAndErrors()
    {
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["CtrlR"] = 300 };
        var targets = Program.ParseVerifyTargets(["CtrlR", "345", "NoSuchKey", "999"], refMap, frameSize: 512);

        Assert.Equal(300, targets[0].Offset);
        Assert.Null(targets[0].Error);

        Assert.Equal(345, targets[1].Offset);
        Assert.Null(targets[1].Error);

        Assert.Null(targets[2].Offset);
        Assert.NotNull(targets[2].Error);

        Assert.Null(targets[3].Offset);
        Assert.NotNull(targets[3].Error);
    }

    [Fact]
    public void BuildReportFileName_SanitizesTruncatesAndOmitsTimestamp()
    {
        Assert.Equal(
            "TopLapRgb-KeySlots-MECHREVO_X6_Test-048D_600B.md",
            Program.BuildReportFileName(" MECHREVO:  X6/Test ", null, "048D_600B"));

        string longName = new string('B', 60);
        Assert.Equal(
            $"TopLapRgb-KeySlots-{new string('B', 48)}-048D_6005.md",
            Program.BuildReportFileName(longName, null, "048D_6005"));
    }

    [Fact]
    public void BuildConsistencySummary_DetectsDuplicatesAndRefConflicts()
    {
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Enter"] = 345,
            ["Backslash"] = 349,
        };
        var raw = new List<(string Key, int Offset)>
        {
            ("Enter", 349),
            ("Backslash", 349),
            ("Enter", 345),
        };

        var issues = Program.BuildConsistencySummary(raw, refMap);
        Assert.Contains(issues, i => i.Kind == "multi_offset_key");
        Assert.Contains(issues, i => i.Kind == "multi_key_offset");
        Assert.Contains(issues, i => i.Kind == "ref_conflict");
    }

    [Fact]
    public void ParseArgs_AcceptsOptionalLayoutAndLayoutOnlyMode()
    {
        var layoutOnly = Program.ParseArgs(["--layout", "layouts/tongfang-ansi-101.json"]);
        Assert.Null(layoutOnly.Error);
        Assert.Equal("layouts/tongfang-ansi-101.json", layoutOnly.LayoutPath);
        Assert.False(layoutOnly.ScanAll);
        Assert.Empty(layoutOnly.VerifyTokens);

        var withVerify = Program.ParseArgs(["--layout=my.json", "--verify", "Enter"]);
        Assert.Null(withVerify.Error);
        Assert.Equal("my.json", withVerify.LayoutPath);
        Assert.Single(withVerify.VerifyTokens);

        Assert.NotNull(Program.ParseArgs(["--layout"]).Error);
        Assert.NotNull(Program.ParseArgs(["--layout="]).Error);
    }

    [Fact]
    public void BuildLayoutTargets_OrdersByYXAndFlagsUnmappedKeys()
    {
        var layout = KeyboardLayout.FromJson("""
        {
          "id": "mini", "name": "Mini", "width": 2, "height": 2,
          "zones": [{ "id": 0, "name": "main" }],
          "leds": [
            { "index": 0, "id": "Space", "label": "Space", "x": 0.5, "y": 0.8, "width": 0.5, "height": 0.1, "zone": 0 },
            { "index": 1, "id": "Enter", "label": "Enter", "x": 0.9, "y": 0.2, "width": 0.1, "height": 0.1, "zone": 0 },
            { "index": 2, "id": "Q", "label": "Q", "x": 0.1, "y": 0.2, "width": 0.1, "height": 0.1, "zone": 0 },
            { "index": 3, "id": "Insert", "label": "Insert", "x": 0.1, "y": 0.5, "width": 0.1, "height": 0.1, "zone": 0 }
          ]
        }
        """);
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Q"] = 61,
            ["Enter"] = 345,
            ["Space"] = 169,
        };

        var targets = Program.BuildLayoutTargets(layout, map);
        Assert.Equal(["Q", "Enter", "Insert", "Space"], targets.Select(t => t.RawToken).ToArray());
        Assert.Equal(61, targets[0].Offset);
        Assert.Null(targets[2].Offset);
        Assert.NotNull(targets[2].Error);
        Assert.Equal(169, targets[3].Offset);

        var labels = Program.BuildLayoutOffsetLabels(layout);
        Assert.Equal("Q", labels[61]);
        Assert.Equal("Enter", labels[345]);
        Assert.Contains("ShiftL", labels[29]);
    }

    [Fact]
    public void BuildReport_IncludesSafetyNoticeVersionStatusAndVerifyTable()
    {
        var dev = new HidDeviceDescriptor(0x048D, 0x600B, 0xFF03, 0x0001, 1, 65, 9, @"\\?\hid#test");
        var ctx = new Program.DeviceContext("MECHREVO CANGLONG Series-X6xR55xY", "X6", "N.1.0");
        var env = new Program.RepoEnvironmentInfo("0.1.0", true, 2, ["tongfang-ansi-101.json (abcd1234)"]);
        var results = new Dictionary<string, int> { ["Enter"] = 345 };
        var verify = new List<Program.VerifyResult> { new("Enter", 345, "match") };
        var issues = new List<Program.ConsistencyIssue>();

        string md = Program.BuildReport(
            dev, ctx, env, "verify", 0x22, 1, results, verify, issues,
            handBackSucceeded: true,
            exitBlackoutStatus: Program.ExitBlackoutFailed,
            failureCodes: [Program.ExitBlackoutFailed],
            note: "test");

        Assert.Contains(Program.SafetyNotice, md);
        Assert.Contains("0.1.0", md);
        Assert.Contains("tongfang-ansi-101.json (abcd1234)", md);
        Assert.Contains("exit_blackout_failed", md);
        Assert.Contains("交还固件状态：`ok`", md);
        Assert.Contains("| `Enter` | 345 | `match` |", md);
    }
}
