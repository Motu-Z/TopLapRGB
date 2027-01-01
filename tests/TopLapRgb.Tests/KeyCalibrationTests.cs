using TopLapRgb.Core;
using Xunit;

namespace TopLapRgb.Tests;

public class KeyCalibrationTests
{
    [Fact]
    public void KeyMapper_DistinguishesLeftRightModifiersAndNumEnter()
    {
        Assert.Equal("ShiftL", KeyCalibrationKeyMapper.ToKeyId(0x2A, extended: false));
        Assert.Equal("ShiftR", KeyCalibrationKeyMapper.ToKeyId(0x36, extended: false));
        Assert.Equal("CtrlL", KeyCalibrationKeyMapper.ToKeyId(0x1D, extended: false));
        Assert.Equal("CtrlR", KeyCalibrationKeyMapper.ToKeyId(0x1D, extended: true));
        Assert.Equal("AltL", KeyCalibrationKeyMapper.ToKeyId(0x38, extended: false));
        Assert.Equal("AltR", KeyCalibrationKeyMapper.ToKeyId(0x38, extended: true));
        Assert.Equal("Enter", KeyCalibrationKeyMapper.ToKeyId(0x1C, extended: false));
        Assert.Equal("NumEnter", KeyCalibrationKeyMapper.ToKeyId(0x1C, extended: true));
        Assert.Equal("WinL", KeyCalibrationKeyMapper.ToKeyId(0x5B, extended: true));
        Assert.Equal("WinR", KeyCalibrationKeyMapper.ToKeyId(0x5C, extended: true));
        Assert.Equal("Menu", KeyCalibrationKeyMapper.ToKeyId(0x5D, extended: true));
        Assert.Equal("ScrLk", KeyCalibrationKeyMapper.ToKeyId(0x46, extended: false));
        Assert.Equal("NumLock", KeyCalibrationKeyMapper.ToKeyId(0x45, extended: false));
        Assert.Equal("Pause", KeyCalibrationKeyMapper.ToKeyId(0x45, extended: false, e1: true));
        Assert.Null(KeyCalibrationKeyMapper.ToKeyId(0x1D, extended: false, e1: true));
        Assert.Null(KeyCalibrationKeyMapper.ToKeyId(0x7F, extended: false));

        // 小键盘与导航键严格按 E0 区分，不受 NumLock 开关影响
        Assert.Equal("Num7", KeyCalibrationKeyMapper.ToKeyId(0x47, extended: false));
        Assert.Equal("Home", KeyCalibrationKeyMapper.ToKeyId(0x47, extended: true));
        Assert.Equal("Num8", KeyCalibrationKeyMapper.ToKeyId(0x48, extended: false));
        Assert.Equal("Up", KeyCalibrationKeyMapper.ToKeyId(0x48, extended: true));
        Assert.Equal("NumDot", KeyCalibrationKeyMapper.ToKeyId(0x53, extended: false));
        Assert.Equal("Del", KeyCalibrationKeyMapper.ToKeyId(0x53, extended: true));
        Assert.Equal("Slash", KeyCalibrationKeyMapper.ToKeyId(0x35, extended: false));
        Assert.Equal("NumDiv", KeyCalibrationKeyMapper.ToKeyId(0x35, extended: true));
        Assert.Equal("NumMul", KeyCalibrationKeyMapper.ToKeyId(0x37, extended: false));
        Assert.Equal("PrtSc", KeyCalibrationKeyMapper.ToKeyId(0x37, extended: true));
        Assert.Equal("NumMinus", KeyCalibrationKeyMapper.ToKeyId(0x4A, extended: false));
        Assert.Equal("NumPlus", KeyCalibrationKeyMapper.ToKeyId(0x4E, extended: false));
        Assert.Equal("Insert", KeyCalibrationKeyMapper.ToKeyId(0x52, extended: true));
        Assert.Equal("Num0", KeyCalibrationKeyMapper.ToKeyId(0x52, extended: false));
        Assert.Null(KeyCalibrationKeyMapper.ToKeyId(0x5B, extended: false));
    }

    [Fact]
    public void CalibrationSession_ReportsPauseSeparatelyFromNumLock()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-22T12:00:00Z");
        var session = new KeyCalibrationSession(() => now, advanceCooldown: TimeSpan.FromMilliseconds(150));
        session.StartForTest(KeyCalibrationMode.All, new Dictionary<string, int>(), new HashSet<int>(), rawFrameSize: 16, rawSlotStride: 4, rawFirstSlotOffset: 1);
        Assert.True(session.HandleRawKeyDown(0x13, false, 0x45, out var snap, e1: true));
        Assert.Equal("Pause", snap!.Recent[0].KeyId);
        session.Skip();
        now = now.AddMilliseconds(200);
        Assert.True(session.HandleRawKeyDown(0x90, false, 0x45, out snap));
        Assert.Equal("NumLock", snap!.Recent[0].KeyId);
    }

    [Fact]
    public void FileNaming_SanitizesTruncatesAndOmitsTimestamp()
    {
        string name = KeyCalibrationFileNaming.BuildFileName(
            "  MECHREVO:  CANGLONG/Series*X6?\"<Test>|Board  ",
            "Fallback",
            "048D:600B");
        Assert.Equal("TopLapRgb-KeySlots-MECHREVO_CANGLONG_Series_X6_Test_Board-048D_600B.md", name);

        string longBoard = new string('A', 60);
        string truncated = KeyCalibrationFileNaming.BuildFileName(longBoard, null, null);
        Assert.Equal($"TopLapRgb-KeySlots-{new string('A', 48)}.md", truncated);

        string fallback = KeyCalibrationFileNaming.BuildFileName(null, "My Laptop", "048D:6005");
        Assert.Equal("TopLapRgb-KeySlots-My_Laptop-048D_6005.md", fallback);
    }

    [Fact]
    public void BuildDiff_ComputesAddedRemappedUnlitRefAndUnlitKeys()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-21T10:00:00Z");
        var session = new KeyCalibrationSession(() => now, advanceCooldown: TimeSpan.FromMilliseconds(150));
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = 1,
            ["B"] = 5,
        };
        var mirrors = new HashSet<int> { 29, 317 };

        // frameSize=16, stride=4, first=1 -> slots [1, 5, 9, 13]
        session.StartForTest(KeyCalibrationMode.All, refMap, mirrors, rawFrameSize: 16, rawSlotStride: 4, rawFirstSlotOffset: 1);

        // offset 1 (ref A) -> user presses C (0x43) => remapped
        Assert.True(session.HandleRawKeyDown(0x43, false, 0x2E, out _));

        // 150ms cooldown blocks rapid duplicate/bounce
        now = now.AddMilliseconds(50);
        Assert.False(session.HandleRawKeyDown(0x44, false, 0x20, out _));

        // offset 5 (ref B) -> skipped => unlitRef
        now = now.AddMilliseconds(200);
        session.Skip();

        // offset 9 (unknown) -> pause_capture ignores key
        session.SetCapturePaused(true);
        Assert.False(session.HandleRawKeyDown(0x45, false, 0x12, out _));
        session.SetCapturePaused(false);

        // offset 9 -> manual label "Logo" => added
        session.ApplyManualLabel("Logo");

        // offset 13 -> skip (not in refMap, so not in unlitRef)
        session.Skip();

        // auto transitions to UnlitCapture after last slot
        Assert.Equal(KeyCalibrationPhase.UnlitCapture, session.Phase);

        // unlit key dedup by (vk, extended, makeCode)
        Assert.True(session.HandleRawKeyDown(0x5D, true, 0x5D, out _));
        Assert.False(session.HandleRawKeyDown(0x5D, true, 0x5D, out _));
        Assert.True(session.HandleRawKeyDown(0x91, false, 0x46, out _));
        Assert.True(session.TryRemoveUnlitKey(0, out var afterRemove));
        Assert.Single(afterRemove.UnlitKeys);
        Assert.Equal("ScrLk", afterRemove.UnlitKeys[0].KeyId);

        CalibrationDiff diff = session.BuildDiff();
        Assert.Single(diff.Added);
        Assert.Equal(9, diff.Added[0].Offset);
        Assert.Equal("Logo", diff.Added[0].Label);

        Assert.Single(diff.Remapped);
        Assert.Equal(1, diff.Remapped[0].Offset);
        Assert.Equal("A", diff.Remapped[0].ExpectedKeyId);
        Assert.Equal("C", diff.Remapped[0].ActualKeyId);

        Assert.Single(diff.UnlitRef);
        Assert.Equal(5, diff.UnlitRef[0].Offset);
        Assert.Equal("B", diff.UnlitRef[0].ExpectedKeyId);

        Assert.Single(diff.UnlitKeys);
        Assert.Equal("ScrLk", diff.UnlitKeys[0].KeyId);
    }

    [Fact]
    public void BuildCurrentRawSweepFrame_LightsOnlyTargetOffsetWithoutMirrors()
    {
        var session = new KeyCalibrationSession();
        // Enter=345、Backslash=349 为两个独立物理键，扫槽时不得连带点亮相邻槽位。
        var refMap = new Dictionary<string, int> { ["Enter"] = 345, ["Backslash"] = 349 };
        var mirrors = new HashSet<int> { 29, 317 };
        session.StartForTest(KeyCalibrationMode.All, refMap, mirrors, rawFrameSize: 512, rawSlotStride: 4, rawFirstSlotOffset: 345);

        byte[] frame = session.BuildCurrentRawSweepFrame();
        Assert.Equal(255, frame[345]);
        Assert.Equal(0, frame[346]);
        Assert.Equal(0, frame[347]);
        Assert.Equal(0, frame[349]); // Backslash 是独立键，不得随 Enter 点亮
        Assert.Equal(255, frame.Sum(b => (int)b));
    }

    [Fact]
    public void VerifyResolver_AcceptsKeyNameAndAlignedOffsetRejectsUnaligned()
    {
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["CtrlR"] = 317,
            ["A"] = 1,
        };

        Assert.True(KeyCalibrationVerifyResolver.TryResolve("  ctrlr ", refMap, 512, 4, 1, out int byName, out string? exp, out _));
        Assert.Equal(317, byName);
        Assert.Equal("CtrlR", exp);

        Assert.True(KeyCalibrationVerifyResolver.TryResolve("9", refMap, 512, 4, 1, out int byOffset, out _, out _));
        Assert.Equal(9, byOffset);

        Assert.False(KeyCalibrationVerifyResolver.TryResolve("2", refMap, 512, 4, 1, out _, out _, out string alignErr));
        Assert.Contains("步长", alignErr);
        Assert.False(KeyCalibrationVerifyResolver.TryResolve("0", refMap, 512, 4, 1, out _, out _, out _));
        Assert.False(KeyCalibrationVerifyResolver.TryResolve("513", refMap, 512, 4, 1, out _, out _, out _));
        Assert.False(KeyCalibrationVerifyResolver.TryResolve("Nope", refMap, 512, 4, 1, out _, out _, out string nameErr));
        Assert.Contains("未知键名", nameErr);
        Assert.False(KeyCalibrationVerifyResolver.TryResolve("", refMap, 512, 4, 1, out _, out _, out _));
    }

    [Fact]
    public void VerifyResolver_AndSession_RejectNonPositiveStride()
    {
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["A"] = 1 };
        Assert.False(KeyCalibrationVerifyResolver.TryResolve("1", refMap, 512, 0, 1, out _, out _, out string strideErr));
        Assert.Contains("步长", strideErr);
        Assert.False(KeyCalibrationVerifyResolver.TryResolve("1", refMap, 0, 4, 1, out _, out _, out _));

        var session = new KeyCalibrationSession();
        var snapshot = session.StartForTest(KeyCalibrationMode.All, refMap, new HashSet<int>(),
            rawFrameSize: 512, rawSlotStride: 0, rawFirstSlotOffset: 1);
        Assert.Equal(0, snapshot.Total);
    }

    [Fact]
    public void VerifyFlow_LightsResolvedSlotAndRecordsVerdicts()
    {
        var session = new KeyCalibrationSession();
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["CtrlR"] = 317,
            ["A"] = 1,
        };
        session.StartForTest(KeyCalibrationMode.Check, refMap, new HashSet<int> { 29, 317 }, rawFrameSize: 512, rawSlotStride: 4, rawFirstSlotOffset: 1);
        Assert.Equal(KeyCalibrationPhase.ColorCheck, session.Phase);

        var s = session.TransitionToVerify();
        Assert.Equal(KeyCalibrationPhase.Verify, s.Phase);

        s = session.ResolveVerifyTarget("CtrlR");
        Assert.Equal(317, s.VerifyOffset);
        Assert.Equal("CtrlR", s.VerifyExpectedKeyId);
        Assert.Null(s.VerifyError);
        byte[] frame = session.BuildCurrentRawVerifyFrame();
        Assert.Equal(255, frame[317]);
        Assert.Equal(0, frame[29]); // 镜像槽位不得连带点亮
        Assert.Equal(255, frame.Sum(b => (int)b));

        s = session.RecordVerify("ok", null);
        Assert.Single(s.VerifyResults);
        Assert.Equal("ok", s.VerifyResults[0].Verdict);
        Assert.Null(s.VerifyOffset); // 判定后熄灭当前目标
        Assert.Equal(0, session.BuildCurrentRawVerifyFrame().Sum(b => (int)b));

        session.ResolveVerifyTarget("Insert");
        Assert.Contains("未知键名", session.GetEventSnapshot().VerifyError);
        session.RecordVerify("ok", null); // 无合法目标，不应记录
        Assert.Single(session.GetEventSnapshot().VerifyResults);

        session.ResolveVerifyTarget("1");
        session.RecordVerify("wrong", "Grave");
        session.ResolveVerifyTarget("5");
        session.RecordVerify("skip", null);
        var final = session.GetEventSnapshot();
        Assert.Equal(3, final.VerifyResults.Count);
        Assert.Equal("Grave", final.VerifyResults[1].ActualLabel);
        Assert.Equal("skip", final.VerifyResults[2].Verdict);

        var ctx = new CalibrationDeviceContext(null, null, null, "048D:600B", "FF03", "0x22");
        var (_, md, _) = session.ExportReport(ctx, null);
        Assert.Contains("| `CtrlR` | 317 | `CtrlR` | 正确 | `-` |", md);
        Assert.Contains("指定键验证：3 项", md);
    }

    [Fact]
    public void ExportReport_AppendsJsonPatchAndDetectsMirrors()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-22T12:00:00Z");
        var session = new KeyCalibrationSession(() => now, advanceCooldown: TimeSpan.FromMilliseconds(150));
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["A"] = 1 };
        session.StartForTest(KeyCalibrationMode.All, refMap, new HashSet<int>(), rawFrameSize: 16, rawSlotStride: 4, rawFirstSlotOffset: 1);

        Assert.True(session.HandleRawKeyDown(0x41, false, 0x1E, out _)); // offset 1 = A
        now = now.AddMilliseconds(200);
        Assert.True(session.HandleRawKeyDown(0x41, false, 0x1E, out _)); // offset 5 同键 → mirror 1->5
        now = now.AddMilliseconds(200);
        Assert.True(session.HandleRawKeyDown(0x42, false, 0x30, out _)); // offset 9 = B
        now = now.AddMilliseconds(200);
        session.Skip(); // offset 13 未映射
        Assert.True(session.HandleRawKeyDown(0x43, false, 0x2E, out _)); // 未亮键 C

        var ctx = new CalibrationDeviceContext("MECHREVO CANGLONG Series-X6xR55xY", "Model-X", "N.1.07", "048D:600B", "FF03", "0x22");
        var (fileName, md, diff) = session.ExportReport(ctx, null);
        Assert.Equal("TopLapRgb-KeySlots-Unknown-048D_600B.md", fileName);
        Assert.DoesNotContain("MECHREVO CANGLONG", md);
        Assert.DoesNotContain("Model-X", md);
        Assert.DoesNotContain("N.1.07", md);
        Assert.Single(diff.Added);
        Assert.Equal(9, diff.Added[0].Offset);
        Assert.Empty(diff.Remapped);

        int marker = md.IndexOf("```json", StringComparison.Ordinal);
        Assert.True(marker >= 0);
        int start = md.IndexOf('\n', marker) + 1;
        int end = md.IndexOf("```", start, StringComparison.Ordinal);
        Assert.True(end > start);
        using var document = System.Text.Json.JsonDocument.Parse(md[start..end]);
        var root = document.RootElement;
        Assert.False(root.TryGetProperty("dmi_board", out _));
        Assert.False(root.TryGetProperty("bios_version", out _));
        Assert.Equal("048D:600B", root.GetProperty("vid_pid").GetString());
        Assert.Equal(9, root.GetProperty("slot_overrides").GetProperty("B").GetInt32());
        Assert.Equal(5, root.GetProperty("mirrors").GetProperty("1").GetInt32());
        Assert.Equal([13], root.GetProperty("unmapped_slots").EnumerateArray().Select(e => e.GetInt32()).ToArray());
        Assert.Equal(["C"], root.GetProperty("unlit_keys").EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray());
    }

    [Fact]
    public void ExportReportDetailed_CalibrationPackageSanitizedByDefaultAndDiagnosticsOptional()
    {
        var layout = MiniLayout();
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Q"] = 61, ["W"] = 65 };
        var session = new KeyCalibrationSession();
        session.StartForTest(KeyCalibrationMode.Check, refMap, new HashSet<int>(), rawFrameSize: 512, layout: layout);
        session.TransitionToSweep(KeyCalibrationMode.Layout);
        session.ConfirmLayoutKey();
        session.RecordLayoutWrong("W");
        session.RecordLayoutUnlit();
        session.ConfirmLayoutKey();

        var ctx = new CalibrationDeviceContext("Board-X", "Model-X", "BIOS-X", "048D:600B", "FF03", "0x22");
        var sanitized = session.ExportReportDetailed(ctx, "note");
        Assert.Equal("TopLapRgb-KeySlots-mini-048D_600B.md", sanitized.FileName);
        Assert.DoesNotContain("Board-X", sanitized.Markdown);
        Assert.DoesNotContain("Model-X", sanitized.Markdown);
        Assert.DoesNotContain("BIOS-X", sanitized.Markdown);
        Assert.DoesNotContain("Board-X", sanitized.CalibrationJson);
        using (var doc = System.Text.Json.JsonDocument.Parse(sanitized.CalibrationJson))
        {
            var root = doc.RootElement;
            Assert.Equal("toplaprgb.calibration", root.GetProperty("format").GetString());
            Assert.Equal(1, root.GetProperty("version").GetInt32());
            Assert.Equal("calibration", root.GetProperty("source").GetString());
            Assert.Equal("experimental", root.GetProperty("status").GetString());
            Assert.Equal("mini", root.GetProperty("layout_id").GetString());
            Assert.Equal(512, root.GetProperty("frame_size").GetInt32());
            Assert.Equal(4, root.GetProperty("slot_stride").GetInt32());
            Assert.Equal(1, root.GetProperty("first_slot_offset").GetInt32());
            Assert.Equal(65, root.GetProperty("slot_overrides").GetProperty("W").GetInt32());
            Assert.Contains("Insert", root.GetProperty("unlit_keys").EnumerateArray().Select(e => e.GetString() ?? string.Empty));
            Assert.False(root.TryGetProperty("diagnostics", out _));
        }

        var withDiagnostics = session.ExportReportDetailed(ctx, null, includeDiagnostics: true);
        Assert.Equal("TopLapRgb-KeySlots-Board-X-048D_600B.md", withDiagnostics.FileName);
        Assert.Contains("Board-X", withDiagnostics.Markdown);
        using (var doc = System.Text.Json.JsonDocument.Parse(withDiagnostics.CalibrationJson))
        {
            var diag = doc.RootElement.GetProperty("diagnostics");
            Assert.Equal("Board-X", diag.GetProperty("dmi_board").GetString());
            Assert.Equal("Model-X", diag.GetProperty("system_model").GetString());
            Assert.Equal("BIOS-X", diag.GetProperty("bios_version").GetString());
        }
    }

    [Fact]
    public void CalibrationPackageCodec_ValidatesFormatFrameLayoutKeysAlignmentAndDuplicates()
    {
        var layout = MiniLayout();
        static CalibrationPackage Package(
            Dictionary<string, int>? overrides,
            string layoutId = "mini",
            int frameSize = 512,
            int slotStride = 4,
            int firstSlotOffset = 1,
            int version = 1,
            string format = "toplaprgb.calibration",
            string source = "calibration",
            string status = "experimental",
            string[]? unlit = null) => new()
            {
                Format = format,
                Version = version,
                Source = source,
                Status = status,
                LayoutId = layoutId,
                FrameSize = frameSize,
                SlotStride = slotStride,
                FirstSlotOffset = firstSlotOffset,
                SlotOverrides = overrides,
                UnlitKeys = unlit,
            };

        static string Json(CalibrationPackage package) => CalibrationPackageCodec.Serialize(package);

        var valid = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int> { ["Q"] = 61, ["W"] = 65 })),
            layout, 512, 4, 1);
        Assert.True(valid.Ok, valid.ErrorText);
        Assert.Equal(2, valid.SlotOverrides!.Count);
        Assert.Equal(61, valid.MergedOverrides!["Q"]);

        var unknownKey = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int> { ["Q"] = 61, ["Nope"] = 69 })),
            layout, 512, 4, 1);
        Assert.False(unknownKey.Ok);
        Assert.Contains("不存在按键", unknownKey.ErrorText);

        var misaligned = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int> { ["Q"] = 62 })),
            layout, 512, 4, 1);
        Assert.False(misaligned.Ok);
        Assert.Contains("未对齐或超出帧范围", misaligned.ErrorText);

        var outOfRange = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int> { ["Q"] = 513 })),
            layout, 512, 4, 1);
        Assert.False(outOfRange.Ok);
        Assert.Contains("未对齐或超出帧范围", outOfRange.ErrorText);

        var wrongLayout = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int> { ["Q"] = 61 }, layoutId: "other")),
            layout, 512, 4, 1);
        Assert.False(wrongLayout.Ok);
        Assert.Contains("布局不匹配", wrongLayout.ErrorText);

        var wrongFrame = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int> { ["Q"] = 61 }, frameSize: 256, slotStride: 2)),
            layout, 512, 4, 1);
        Assert.False(wrongFrame.Ok);
        Assert.Contains("帧参数不匹配", wrongFrame.ErrorText);

        var wrongHeader = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int> { ["Q"] = 61 }, version: 2, format: "x", source: "y", status: "z")),
            layout, 512, 4, 1);
        Assert.False(wrongHeader.Ok);
        Assert.Contains("format 必须为", wrongHeader.ErrorText);
        Assert.Contains("不支持的校准 JSON 版本", wrongHeader.ErrorText);
        Assert.Contains("source 必须为", wrongHeader.ErrorText);
        Assert.Contains("status 必须为", wrongHeader.ErrorText);

        var duplicateInFile = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int> { ["Q"] = 61, ["W"] = 61 })),
            layout, 512, 4, 1);
        Assert.False(duplicateInFile.Ok);
        Assert.Contains("重复绑定", duplicateInFile.ErrorText);

        var duplicateWithExisting = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int> { ["Q"] = 61 })),
            layout, 512, 4, 1,
            new Dictionary<string, int> { ["W"] = 61 });
        Assert.False(duplicateWithExisting.Ok);
        Assert.Contains("重复绑定", duplicateWithExisting.ErrorText);

        var unknownUnlit = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int> { ["Q"] = 61 }, unlit: ["Nope"])),
            layout, 512, 4, 1);
        Assert.False(unknownUnlit.Ok);
        Assert.Contains("unlit_keys", unknownUnlit.ErrorText);

        var empty = CalibrationPackageCodec.Validate(
            Json(Package(new Dictionary<string, int>())),
            layout, 512, 4, 1);
        Assert.False(empty.Ok);
        Assert.Contains("没有可导入的键位", empty.ErrorText);

        var malformed = CalibrationPackageCodec.Validate("{broken", layout, 512, 4, 1);
        Assert.False(malformed.Ok);
        Assert.Contains("语法错误", malformed.ErrorText);
    }

    private static KeyboardLayout MiniLayout() => KeyboardLayout.FromJson("""
        {
          "id": "mini", "name": "Mini", "width": 1, "height": 1,
          "zones": [{ "id": 0, "name": "main" }],
          "mirrors": { "5": [29, 53], "345": 321 },
          "leds": [
            { "index": 0, "id": "Space", "label": "Space", "x": 0.5, "y": 0.8, "width": 0.2, "height": 0.1, "zone": 0 },
            { "index": 1, "id": "W", "label": "W", "x": 0.5, "y": 0.2, "width": 0.1, "height": 0.1, "zone": 0 },
            { "index": 2, "id": "Q", "label": "Q", "x": 0.1, "y": 0.2, "width": 0.1, "height": 0.1, "zone": 0 },
            { "index": 3, "id": "Insert", "label": "Insert", "x": 0.1, "y": 0.5, "width": 0.1, "height": 0.1, "zone": 0 }
          ]
        }
        """);

    [Fact]
    public void LayoutMode_SweepsInYXOrder_AndRecordsOverridesConflictsAndUnlit()
    {
        var layout = MiniLayout();
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Q"] = 61,
            ["W"] = 65,
            ["Space"] = 169,
        };
        var session = new KeyCalibrationSession();
        session.StartForTest(KeyCalibrationMode.Check, refMap, new HashSet<int>(), rawFrameSize: 512, layout: layout);
        var snap = session.TransitionToSweep(KeyCalibrationMode.Layout);
        Assert.Equal(KeyCalibrationPhase.Sweep, snap.Phase);
        Assert.Equal(4, snap.Total);
        Assert.Equal("Q", snap.CurrentKeyId);
        Assert.Equal(61, snap.CurrentOffset);

        snap = session.ConfirmLayoutKey();
        Assert.Equal("W", snap.CurrentKeyId);

        snap = session.RecordLayoutWrong("E");
        Assert.Equal("Insert", snap.CurrentKeyId);
        Assert.Null(snap.CurrentOffset);
        Assert.Contains(snap.Conflicts!, c => c.Kind == "slot_conflict" && c.Offset == 65 && c.ActualKeyId == "E");
        Assert.Contains(snap.Conflicts!, c => c.Kind == "duplicate_binding" && c.Offset == 65);

        snap = session.RecordLayoutUnlit();
        Assert.Equal("Space", snap.CurrentKeyId);

        snap = session.ConfirmLayoutKey();
        Assert.Equal(KeyCalibrationPhase.Result, snap.Phase);
        Assert.Equal(61, snap.KeyOverrides!["Q"]);
        Assert.Equal(65, snap.KeyOverrides!["E"]);
        Assert.Equal(169, snap.KeyOverrides!["Space"]);
        Assert.Contains(snap.UnlitLayoutKeys!, u => u.KeyId == "Insert");

        snap = session.Back();
        Assert.Equal(KeyCalibrationPhase.Sweep, snap.Phase);
        Assert.Equal("Space", snap.CurrentKeyId);
    }

    [Fact]
    public void VerifyFlow_SupportsCandidateInputAndSlotStepping()
    {
        var layout = MiniLayout();
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Q"] = 61,
            ["W"] = 65,
            ["Space"] = 169,
        };
        var session = new KeyCalibrationSession();
        session.StartForTest(KeyCalibrationMode.Check, refMap, new HashSet<int>(), rawFrameSize: 512, layout: layout);
        session.TransitionToVerify();
        var snap = session.ResolveVerifyTarget("Q");
        Assert.Equal(61, snap.VerifyOffset);
        Assert.Equal("Q", snap.VerifyExpectedKeyId);

        snap = session.StepVerifyTarget(1);
        Assert.Equal(65, snap.VerifyOffset);
        Assert.Equal("Q", snap.VerifyExpectedKeyId);

        snap = session.ResolveVerifyCandidate("69");
        Assert.Equal(69, snap.VerifyOffset);
        Assert.Equal("Q", snap.VerifyExpectedKeyId);
        Assert.Null(snap.VerifyError);

        snap = session.ResolveVerifyCandidate("2");
        Assert.Contains("步长", snap.VerifyError);

        snap = session.RecordVerify("ok", null);
        Assert.Equal(69, snap.KeyOverrides!["Q"]);
    }

    [Fact]
    public void ExportReportDetailed_EmitsLayoutPatchJson()
    {
        var layout = MiniLayout();
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Q"] = 61, ["W"] = 65 };
        var session = new KeyCalibrationSession();
        session.StartForTest(KeyCalibrationMode.Check, refMap, new HashSet<int>(), rawFrameSize: 512, layout: layout);
        session.TransitionToSweep(KeyCalibrationMode.Layout);
        session.ConfirmLayoutKey();
        session.RecordLayoutWrong("E");
        session.Skip();

        var ctx = new CalibrationDeviceContext("Board", "Model", "BIOS", "048D:600B", "FF03", "0x22");
        CalibrationExportResult result = session.ExportReportDetailed(ctx, "note");
        using var doc = System.Text.Json.JsonDocument.Parse(result.LayoutPatchJson);
        var root = doc.RootElement;
        Assert.Equal("mini", root.GetProperty("layout_id").GetString());
        Assert.Equal("Mini", root.GetProperty("layout_name").GetString());
        Assert.False(root.GetProperty("slot_overrides").TryGetProperty("Q", out _));
        Assert.Equal(65, root.GetProperty("slot_overrides").GetProperty("E").GetInt32());
        Assert.Equal([29, 53], root.GetProperty("mirrors").GetProperty("5").EnumerateArray().Select(e => e.GetInt32()).ToArray());
        Assert.Equal(321, root.GetProperty("mirrors").GetProperty("345").GetInt32());
        Assert.Contains("布局校准结果", result.Markdown);
    }

    [Fact]
    public void LayoutMode_IgnoresBaselineKeysOutsideLayoutInConflicts()
    {
        var layout = MiniLayout();
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Q"] = 61,
            ["W"] = 65,
            ["Space"] = 169,
            ["Insert"] = 333,
            ["NumLock"] = 65, // 同方基线键，不在 85 键 GM5/迷你布局 leds 内
            ["Copilot"] = 169,
        };
        var session = new KeyCalibrationSession();
        session.StartForTest(KeyCalibrationMode.Check, refMap, new HashSet<int>(), rawFrameSize: 512, layout: layout);
        session.TransitionToSweep(KeyCalibrationMode.Layout);
        session.ConfirmLayoutKey();
        session.ConfirmLayoutKey();
        session.ConfirmLayoutKey();
        session.ConfirmLayoutKey();
        var snap = session.GetEventSnapshot();
        Assert.Equal(KeyCalibrationPhase.Result, snap.Phase);
        Assert.DoesNotContain(snap.Conflicts!, c => c.Kind == "duplicate_binding");
    }

    [Fact]
    public void ExportReport_RemovesConfirmedBoundKeysFromUnlitKeys()
    {
        var refMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Down"] = 337 };
        var session = new KeyCalibrationSession();
        session.StartForTest(KeyCalibrationMode.Check, refMap, new HashSet<int>(), rawFrameSize: 512, rawSlotStride: 4, rawFirstSlotOffset: 1);
        session.TransitionToVerify();
        session.ResolveVerifyTarget("Down");
        session.ResolveVerifyCandidate("341");
        session.RecordVerify("ok", null);
        session.TransitionToUnlitCapture();
        Assert.True(session.HandleRawKeyDown(0x28, true, 0x50, out _)); // 物理 Down

        var ctx = new CalibrationDeviceContext("Board", "Model", "BIOS", "048D:6006", "FF03", "0x22");
        var result = session.ExportReportDetailed(ctx, null);
        using var doc = System.Text.Json.JsonDocument.Parse(result.LayoutPatchJson);
        var root = doc.RootElement;
        Assert.Equal(341, root.GetProperty("slot_overrides").GetProperty("Down").GetInt32());
        Assert.DoesNotContain("Down", root.GetProperty("unlit_keys").EnumerateArray().Select(e => e.GetString() ?? string.Empty));
    }

    [Fact]
    public void ExportReport_DetectsChainedOneToManyMirrors()
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-12-22T12:00:00Z");
        var session = new KeyCalibrationSession(() => now, advanceCooldown: TimeSpan.FromMilliseconds(150));
        session.StartForTest(KeyCalibrationMode.All, new Dictionary<string, int>(), new HashSet<int>(),
            rawFrameSize: 64, rawSlotStride: 4, rawFirstSlotOffset: 1);
        session.Skip(); // offset 1
        now = now.AddMilliseconds(200);
        Assert.True(session.HandleRawKeyDown(0x2A, false, 0x2A, out _)); // offset 5 ShiftL
        now = now.AddMilliseconds(200);
        Assert.True(session.HandleRawKeyDown(0x2A, false, 0x2A, out _)); // offset 9 镜像
        now = now.AddMilliseconds(200);
        Assert.True(session.HandleRawKeyDown(0x2A, false, 0x2A, out _)); // offset 13 同源第 3 目标

        var ctx = new CalibrationDeviceContext("Board", "Model", "BIOS", "048D:6006", "FF03", "0x22");
        var result = session.ExportReportDetailed(ctx, null);
        using var doc = System.Text.Json.JsonDocument.Parse(result.LayoutPatchJson);
        Assert.Equal([9, 13], doc.RootElement.GetProperty("mirrors").GetProperty("5")
            .EnumerateArray().Select(e => e.GetInt32()).ToArray());
    }

    [Fact]
    public void ExportReport_UsesOffsetSuffixForDuplicateKeyNames()
    {
        var session = new KeyCalibrationSession();
        session.StartForTest(
            KeyCalibrationMode.All,
            new Dictionary<string, int>(),
            new HashSet<int>(),
            rawFrameSize: 16,
            rawSlotStride: 4,
            rawFirstSlotOffset: 1);

        session.ApplyManualLabel("WinL");
        session.ApplyManualLabel("WinL");

        var context = new CalibrationDeviceContext(null, null, null, "048D:600B", "FF03", "0x22");
        var (_, markdown, _) = session.ExportReport(context, null);

        Assert.Contains("WinL = 1", markdown);
        Assert.Contains("WinL (offset=5) = 5", markdown);
    }
}
