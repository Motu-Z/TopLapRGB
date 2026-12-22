using System.Text;

namespace TopLapRgb.Core;

public enum KeyCalibrationPhase
{
    Idle,
    ColorCheck,
    Verify,
    Sweep,
    UnlitCapture,
}

public enum KeyCalibrationMode
{
    Check,
    Unknown,
    All,
}

public sealed record CalibrationCapturedKey(
    int Vk,
    bool Extended,
    ushort MakeCode,
    string? KeyId,
    string Label);

public sealed record CalibrationRecentEntry(
    int Offset,
    string Label,
    string? KeyId,
    int? Vk = null,
    bool Extended = false,
    ushort MakeCode = 0);

public sealed record CalibrationVerifyEntry(
    string Input,
    int Offset,
    string Verdict,
    string? ExpectedKeyId,
    string? ActualLabel);

public sealed record CalibrationDiffAdded(int Offset, string Label, string? KeyId);
public sealed record CalibrationDiffRemapped(int Offset, string ExpectedKeyId, string ActualLabel, string? ActualKeyId);
public sealed record CalibrationDiffUnlitRef(int Offset, string ExpectedKeyId);

public sealed record CalibrationDiff(
    IReadOnlyList<CalibrationDiffAdded> Added,
    IReadOnlyList<CalibrationDiffRemapped> Remapped,
    IReadOnlyList<CalibrationDiffUnlitRef> UnlitRef,
    IReadOnlyList<CalibrationCapturedKey> UnlitKeys);

public sealed record CalibrationEventSnapshot(
    KeyCalibrationPhase Phase,
    KeyCalibrationMode Mode,
    int Index,
    int Total,
    int? CurrentOffset,
    bool CapturePaused,
    int CapturedCount,
    IReadOnlyList<CalibrationRecentEntry> Recent,
    IReadOnlyList<CalibrationCapturedKey> UnlitKeys,
    string? VerifyInput = null,
    int? VerifyOffset = null,
    string? VerifyExpectedKeyId = null,
    string? VerifyError = null,
    IReadOnlyList<CalibrationVerifyEntry> VerifyResults = null!);

public sealed record CalibrationDeviceContext(
    string? DmiBoard,
    string? SystemModel,
    string? BiosVersion,
    string? VidPid,
    string? UsagePage,
    string? FirmwareVersion);

public static class KeyCalibrationFileNaming
{
    public const int MaxBoardSegmentLength = 48;

    public static string SanitizeBoardName(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "Unknown";
        var sb = new StringBuilder(input.Length);
        bool lastUnderscore = false;
        foreach (char ch in input.Trim())
        {
            bool invalid = char.IsWhiteSpace(ch) || ch is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|';
            if (invalid)
            {
                if (!lastUnderscore)
                {
                    sb.Append('_');
                    lastUnderscore = true;
                }
            }
            else
            {
                sb.Append(ch);
                lastUnderscore = ch == '_';
            }
        }
        string cleaned = sb.ToString().Trim('_');
        if (cleaned.Length > MaxBoardSegmentLength)
            cleaned = cleaned[..MaxBoardSegmentLength].TrimEnd('_');
        return cleaned.Length == 0 ? "Unknown" : cleaned;
    }

    public static string BuildFileName(string? dmiBoard, string? systemModel, string? vidPid)
    {
        string rawBoard = !string.IsNullOrWhiteSpace(dmiBoard)
            ? dmiBoard
            : !string.IsNullOrWhiteSpace(systemModel)
                ? systemModel
                : "Unknown";
        string board = SanitizeBoardName(rawBoard);
        if (string.IsNullOrWhiteSpace(vidPid))
            return $"TopLapRgb-KeySlots-{board}.md";
        string vp = SanitizeBoardName(vidPid.Replace(':', '_'));
        return $"TopLapRgb-KeySlots-{board}-{vp}.md";
    }
}

/// <summary>纯函数按键映射：(vk, extended, makeCode) -> 规范 keyId。不依赖任何平台 API。</summary>
public static class KeyCalibrationKeyMapper
{
    public static string? ToKeyId(int vk, bool extended, ushort makeCode)
    {
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x7B) return "F" + (vk - 0x6F);
        if (vk is >= 0x60 and <= 0x69) return "Numpad" + (vk - 0x60);

        return vk switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => extended ? "NumEnter" : "Enter",
            0x10 => makeCode == 0x36 ? "ShiftR" : "ShiftL",
            0x11 => extended ? "CtrlR" : "CtrlL",
            0x12 => extended ? "AltR" : "AltL",
            0x13 => "Pause",
            0x14 => "CapsLock",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "PgUp",
            0x22 => "PgDn",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "ArrowLeft",
            0x26 => "ArrowUp",
            0x27 => "ArrowRight",
            0x28 => "ArrowDown",
            0x2C => "PrtSc",
            0x2D => "Insert",
            0x2E => "Delete",
            0x5B => "WinL",
            0x5C => "WinR",
            0x5D => "Menu",
            0x6A => "NumpadMul",
            0x6B => "NumpadPlus",
            0x6D => "NumpadMinus",
            0x6E => "NumpadDecimal",
            0x6F => "NumpadDiv",
            0x90 => "NumLock",
            0x91 => "ScrLk",
            0xA0 => "ShiftL",
            0xA1 => "ShiftR",
            0xA2 => "CtrlL",
            0xA3 => "CtrlR",
            0xA4 => "AltL",
            0xA5 => "AltR",
            0xBA => "Semicolon",
            0xBB => "Equals",
            0xBC => "Comma",
            0xBD => "Minus",
            0xBE => "Period",
            0xBF => extended ? "NumpadDiv" : "Slash",
            0xC0 => "Grave",
            0xDB => "BracketL",
            0xDC => "Backslash",
            0xDD => "BracketR",
            0xDE => "Quote",
            0xE2 => "ISO_Backslash",
            _ => null,
        };
    }

    public static string DescribeKey(int vk, bool extended, ushort makeCode, string? keyId) =>
        keyId ?? $"VK_0x{vk:X2}_E{(extended ? 1 : 0)}_SC_0x{makeCode:X2}";
}

/// <summary>纯函数：把用户输入的键名或 offset 解析为合法槽位。数字须落在步长网格内。</summary>
public static class KeyCalibrationVerifyResolver
{
    public static bool TryResolve(
        string? input,
        IReadOnlyDictionary<string, int> refKeyMap,
        int frameSize,
        int stride,
        int firstOffset,
        out int offset,
        out string? expectedKeyId,
        out string error)
    {
        offset = 0;
        expectedKeyId = null;
        error = string.Empty;
        string trimmed = (input ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            error = "请输入键名或 offset";
            return false;
        }

        if (int.TryParse(trimmed, out int numeric))
        {
            if (numeric < firstOffset || (numeric - firstOffset) % stride != 0 || numeric + 2 >= frameSize)
            {
                error = $"offset 须为 {firstOffset} 起、步长 {stride} 的槽位（最大 {frameSize - 3}）";
                return false;
            }
            offset = numeric;
        }
        else
        {
            bool found = false;
            foreach (var (key, value) in refKeyMap)
            {
                if (string.Equals(key, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    offset = value;
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                error = $"未知键名：{trimmed}";
                return false;
            }
        }

        foreach (var (key, value) in refKeyMap)
        {
            if (value == offset)
            {
                expectedKeyId = key;
                break;
            }
        }
        return true;
    }
}

/// <summary>纯线程安全键位校准状态机。前端 Sweep 阶段严禁暴露参考键名以保证盲测。</summary>
public sealed class KeyCalibrationSession
{
    public static readonly TimeSpan DefaultAdvanceCooldown = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(5);

    private static readonly LinearRgba[] RowPalette =
    [
        new(1.00f, 0.08f, 0.08f, 1f), // 红
        new(1.00f, 0.42f, 0.02f, 1f), // 橙
        new(0.08f, 0.95f, 0.16f, 1f), // 绿
        new(0.04f, 0.85f, 0.95f, 1f), // 青
        new(0.10f, 0.30f, 1.00f, 1f), // 蓝
        new(0.75f, 0.12f, 1.00f, 1f), // 紫
    ];

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _advanceCooldown;
    private readonly TimeSpan _idleTimeout;

    private IReadOnlyDictionary<string, int> _refKeyMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    private Dictionary<int, string> _refOffsetToKey = new();
    private HashSet<int> _refMirrorOffsets = new();
    private int _rawFrameSize = 512;
    private int _rawSlotStride = 4;
    private int _rawFirstSlotOffset = 1;

    private KeyCalibrationPhase _phase = KeyCalibrationPhase.Idle;
    private KeyCalibrationMode _mode = KeyCalibrationMode.Check;
    private List<int> _slots = new();
    private int _index;
    private bool _capturePaused;
    private DateTimeOffset _lastAdvanceUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastActivityUtc = DateTimeOffset.MinValue;

    private readonly Dictionary<int, CalibrationRecentEntry> _recordedByOffset = new();
    private readonly HashSet<int> _skippedOffsets = new();
    private readonly List<CalibrationRecentEntry> _recent = new();
    private readonly List<CalibrationCapturedKey> _unlitKeys = new();
    private readonly HashSet<(int Vk, bool Extended, ushort MakeCode)> _unlitSet = new();

    private readonly List<CalibrationVerifyEntry> _verifyResults = new();
    private string? _verifyInput;
    private int? _verifyOffset;
    private string? _verifyExpectedKeyId;
    private string? _verifyError;

    public KeyCalibrationSession(
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? advanceCooldown = null,
        TimeSpan? idleTimeout = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _advanceCooldown = advanceCooldown ?? DefaultAdvanceCooldown;
        _idleTimeout = idleTimeout ?? DefaultIdleTimeout;
    }

    public bool IsActive
    {
        get { lock (_gate) return _phase != KeyCalibrationPhase.Idle; }
    }

    public bool CapturePaused
    {
        get { lock (_gate) return _capturePaused; }
    }

    public KeyCalibrationPhase Phase
    {
        get { lock (_gate) return _phase; }
    }

    public CalibrationEventSnapshot Start(
        KeyCalibrationMode mode,
        IRawSlotTestable rawTarget)
    {
        ArgumentNullException.ThrowIfNull(rawTarget);
        lock (_gate)
        {
            _rawFrameSize = rawTarget.RawFrameSize;
            _rawSlotStride = rawTarget.RawSlotStride;
            _rawFirstSlotOffset = rawTarget.RawFirstSlotOffset;
            _refKeyMap = new Dictionary<string, int>(rawTarget.GetReferenceKeyMap(), StringComparer.OrdinalIgnoreCase);
            _refOffsetToKey = BuildOffsetToKeyMap(_refKeyMap);
            _refMirrorOffsets = new HashSet<int>(rawTarget.GetReferenceMirrorOffsets());

            ResetProgressLocked();
            _mode = mode;
            _lastActivityUtc = _utcNow();
            _lastAdvanceUtc = DateTimeOffset.MinValue;

            if (mode == KeyCalibrationMode.Check)
            {
                _phase = KeyCalibrationPhase.ColorCheck;
                _slots.Clear();
            }
            else
            {
                _phase = KeyCalibrationPhase.Sweep;
                _slots = BuildSlotsLocked(mode);
            }

            return BuildSnapshotLocked();
        }
    }

    public CalibrationEventSnapshot StartForTest(
        KeyCalibrationMode mode,
        IReadOnlyDictionary<string, int> refKeyMap,
        IReadOnlySet<int> refMirrorOffsets,
        int rawFrameSize = 512,
        int rawSlotStride = 4,
        int rawFirstSlotOffset = 1)
    {
        lock (_gate)
        {
            _rawFrameSize = rawFrameSize;
            _rawSlotStride = rawSlotStride;
            _rawFirstSlotOffset = rawFirstSlotOffset;
            _refKeyMap = new Dictionary<string, int>(refKeyMap, StringComparer.OrdinalIgnoreCase);
            _refOffsetToKey = BuildOffsetToKeyMap(_refKeyMap);
            _refMirrorOffsets = new HashSet<int>(refMirrorOffsets);

            ResetProgressLocked();
            _mode = mode;
            _lastActivityUtc = _utcNow();
            _lastAdvanceUtc = DateTimeOffset.MinValue;

            if (mode == KeyCalibrationMode.Check)
            {
                _phase = KeyCalibrationPhase.ColorCheck;
                _slots.Clear();
            }
            else
            {
                _phase = KeyCalibrationPhase.Sweep;
                _slots = BuildSlotsLocked(mode);
            }

            return BuildSnapshotLocked();
        }
    }

    public CalibrationEventSnapshot Stop()
    {
        lock (_gate)
        {
            _phase = KeyCalibrationPhase.Idle;
            _capturePaused = false;
            return BuildSnapshotLocked();
        }
    }

    public bool CheckTimeout(out CalibrationEventSnapshot? snapshot)
    {
        lock (_gate)
        {
            if (_phase == KeyCalibrationPhase.Idle)
            {
                snapshot = null;
                return false;
            }
            if (_utcNow() - _lastActivityUtc < _idleTimeout)
            {
                snapshot = null;
                return false;
            }
            _phase = KeyCalibrationPhase.Idle;
            _capturePaused = false;
            snapshot = BuildSnapshotLocked();
            return true;
        }
    }

    public void SetCapturePaused(bool paused)
    {
        lock (_gate)
        {
            _capturePaused = paused;
            _lastActivityUtc = _utcNow();
        }
    }

    /// <summary>从分色自检进入指定键验证：保留参考映射，清空验证结果。</summary>
    public CalibrationEventSnapshot TransitionToVerify()
    {
        lock (_gate)
        {
            if (_phase == KeyCalibrationPhase.Idle) return BuildSnapshotLocked();
            _phase = KeyCalibrationPhase.Verify;
            _capturePaused = false;
            _verifyResults.Clear();
            ClearVerifyTargetLocked();
            _lastActivityUtc = _utcNow();
            return BuildSnapshotLocked();
        }
    }

    /// <summary>解析键名或 offset 为当前待验证槽位；解析失败保留错误供界面回显。</summary>
    public CalibrationEventSnapshot ResolveVerifyTarget(string input)
    {
        lock (_gate)
        {
            ClearVerifyTargetLocked();
            _verifyInput = input ?? string.Empty;
            if (_phase != KeyCalibrationPhase.Verify)
            {
                _verifyError = "当前未处于验证模式";
                return BuildSnapshotLocked();
            }
            if (!KeyCalibrationVerifyResolver.TryResolve(
                    input, _refKeyMap, _rawFrameSize, _rawSlotStride, _rawFirstSlotOffset,
                    out int offset, out string? expected, out string error))
            {
                _verifyError = error;
                return BuildSnapshotLocked();
            }
            _verifyOffset = offset;
            _verifyExpectedKeyId = expected;
            _lastActivityUtc = _utcNow();
            return BuildSnapshotLocked();
        }
    }

    public CalibrationEventSnapshot ClearVerifyTarget()
    {
        lock (_gate)
        {
            ClearVerifyTargetLocked();
            _lastActivityUtc = _utcNow();
            return BuildSnapshotLocked();
        }
    }

    /// <summary>记录当前槽位判定：ok / wrong / skip。wrong 时记录用户看到的实际键名。</summary>
    public CalibrationEventSnapshot RecordVerify(string verdict, string? actualLabel)
    {
        lock (_gate)
        {
            if (_phase == KeyCalibrationPhase.Verify && _verifyOffset is int offset)
            {
                string v = (verdict ?? string.Empty).Trim().ToLowerInvariant();
                if (v is "ok" or "wrong" or "skip")
                {
                    _verifyResults.Add(new CalibrationVerifyEntry(
                        _verifyInput ?? string.Empty,
                        offset,
                        v,
                        _verifyExpectedKeyId,
                        string.IsNullOrWhiteSpace(actualLabel) ? null : actualLabel.Trim()));
                    ClearVerifyTargetLocked();
                }
            }
            _lastActivityUtc = _utcNow();
            return BuildSnapshotLocked();
        }
    }

    public CalibrationEventSnapshot TransitionToSweep(KeyCalibrationMode mode)
    {
        lock (_gate)
        {
            if (_phase == KeyCalibrationPhase.Idle) return BuildSnapshotLocked();
            ResetProgressLocked();
            _mode = mode == KeyCalibrationMode.Check ? KeyCalibrationMode.Unknown : mode;
            _slots = BuildSlotsLocked(_mode);
            _phase = _slots.Count > 0 ? KeyCalibrationPhase.Sweep : KeyCalibrationPhase.UnlitCapture;
            _lastActivityUtc = _utcNow();
            _lastAdvanceUtc = _lastActivityUtc;
            return BuildSnapshotLocked();
        }
    }

    public CalibrationEventSnapshot TransitionToUnlitCapture()
    {
        lock (_gate)
        {
            if (_phase == KeyCalibrationPhase.Idle) return BuildSnapshotLocked();
            _phase = KeyCalibrationPhase.UnlitCapture;
            _capturePaused = false;
            _lastActivityUtc = _utcNow();
            return BuildSnapshotLocked();
        }
    }

    public CalibrationEventSnapshot Skip()
    {
        lock (_gate)
        {
            if (_phase != KeyCalibrationPhase.Sweep || _index >= _slots.Count) return BuildSnapshotLocked();
            int offset = _slots[_index];
            _recordedByOffset.Remove(offset);
            _skippedOffsets.Add(offset);
            _lastActivityUtc = _utcNow();
            _lastAdvanceUtc = _lastActivityUtc;
            AdvanceLocked();
            return BuildSnapshotLocked();
        }
    }

    public CalibrationEventSnapshot Back()
    {
        lock (_gate)
        {
            if (_phase == KeyCalibrationPhase.UnlitCapture && _slots.Count > 0)
            {
                _phase = KeyCalibrationPhase.Sweep;
                _index = Math.Max(0, _slots.Count - 1);
            }
            else if (_phase == KeyCalibrationPhase.Sweep && _index > 0)
            {
                _index--;
            }
            _lastActivityUtc = _utcNow();
            _lastAdvanceUtc = _lastActivityUtc;
            return BuildSnapshotLocked();
        }
    }

    public CalibrationEventSnapshot ApplyManualLabel(string label)
    {
        lock (_gate)
        {
            if (_phase != KeyCalibrationPhase.Sweep || _index >= _slots.Count) return BuildSnapshotLocked();
            string cleaned = (label ?? string.Empty).Trim();
            if (cleaned.Length == 0) return BuildSnapshotLocked();
            int offset = _slots[_index];
            var entry = new CalibrationRecentEntry(offset, cleaned, cleaned);
            RecordEntryLocked(entry);
            AdvanceLocked();
            return BuildSnapshotLocked();
        }
    }

    public bool TryRemoveUnlitKey(int index, out CalibrationEventSnapshot snapshot)
    {
        lock (_gate)
        {
            if (index < 0 || index >= _unlitKeys.Count)
            {
                snapshot = BuildSnapshotLocked();
                return false;
            }
            var item = _unlitKeys[index];
            _unlitKeys.RemoveAt(index);
            _unlitSet.Remove((item.Vk, item.Extended, item.MakeCode));
            _lastActivityUtc = _utcNow();
            snapshot = BuildSnapshotLocked();
            return true;
        }
    }

    /// <summary>处理已去重的物理按键按下事件。返回 true 表示状态已变更并应推送 cal_event。</summary>
    public bool HandleRawKeyDown(int vk, bool extended, ushort makeCode, out CalibrationEventSnapshot? snapshot)
    {
        lock (_gate)
        {
            snapshot = null;
            if (_phase is KeyCalibrationPhase.Idle or KeyCalibrationPhase.ColorCheck or KeyCalibrationPhase.Verify) return false;
            if (_capturePaused) return false;

            DateTimeOffset now = _utcNow();
            _lastActivityUtc = now;

            string? keyId = KeyCalibrationKeyMapper.ToKeyId(vk, extended, makeCode);
            string label = KeyCalibrationKeyMapper.DescribeKey(vk, extended, makeCode, keyId);

            if (_phase == KeyCalibrationPhase.UnlitCapture)
            {
                var pressKey = (vk, extended, makeCode);
                if (!_unlitSet.Add(pressKey)) return false;
                _unlitKeys.Add(new CalibrationCapturedKey(vk, extended, makeCode, keyId, label));
                snapshot = BuildSnapshotLocked();
                return true;
            }

            if (_phase == KeyCalibrationPhase.Sweep)
            {
                if (_index >= _slots.Count) return false;
                if (now - _lastAdvanceUtc < _advanceCooldown) return false;

                int offset = _slots[_index];
                var entry = new CalibrationRecentEntry(offset, label, keyId, vk, extended, makeCode);
                RecordEntryLocked(entry);
                _lastAdvanceUtc = now;
                AdvanceLocked();
                snapshot = BuildSnapshotLocked();
                return true;
            }

            return false;
        }
    }

    public CalibrationEventSnapshot GetEventSnapshot()
    {
        lock (_gate) return BuildSnapshotLocked();
    }

    /// <summary>构建仅在当前 offset 点亮纯红的原始帧（绕过任何镜像映射）。</summary>
    public byte[] BuildCurrentRawSweepFrame()
    {
        lock (_gate)
        {
            var frame = new byte[_rawFrameSize];
            if (_phase == KeyCalibrationPhase.Sweep && _index < _slots.Count)
            {
                int offset = _slots[_index];
                if (offset >= 0 && offset + 2 < frame.Length)
                {
                    frame[offset] = 255;
                    frame[offset + 1] = 0;
                    frame[offset + 2] = 0;
                }
            }
            return frame;
        }
    }

    /// <summary>构建仅点亮当前验证槽位的原始帧（绕过镜像）。无合法目标时返回全黑帧。</summary>
    public byte[] BuildCurrentRawVerifyFrame()
    {
        lock (_gate)
        {
            var frame = new byte[_rawFrameSize];
            if (_phase == KeyCalibrationPhase.Verify && _verifyOffset is int offset
                && offset >= 0 && offset + 2 < frame.Length)
            {
                frame[offset] = 255;
                frame[offset + 1] = 0;
                frame[offset + 2] = 0;
            }
            return frame;
        }
    }

    /// <summary>ColorCheck 阶段按 y 坐标分 6 行着色（红/橙/绿/青/蓝/紫），同行按 x 做 0.35–1.0 明暗渐变。</summary>
    public static LinearRgba[] BuildColorCheckFrame(KeyboardLayout layout)
    {
        var leds = layout.Leds;
        var frame = new LinearRgba[leds.Length];
        if (leds.Length == 0) return frame;

        float minY = float.MaxValue, maxY = float.MinValue;
        float minX = float.MaxValue, maxX = float.MinValue;
        for (int i = 0; i < leds.Length; i++)
        {
            float cy = leds[i].Y + leds[i].Height * 0.5f;
            float cx = leds[i].X + leds[i].Width * 0.5f;
            if (cy < minY) minY = cy;
            if (cy > maxY) maxY = cy;
            if (cx < minX) minX = cx;
            if (cx > maxX) maxX = cx;
        }

        float spanY = Math.Max(0.001f, maxY - minY);
        float spanX = Math.Max(0.001f, maxX - minX);

        for (int i = 0; i < leds.Length; i++)
        {
            float cy = leds[i].Y + leds[i].Height * 0.5f;
            float cx = leds[i].X + leds[i].Width * 0.5f;
            int row = Math.Clamp((int)MathF.Floor(((cy - minY) / spanY) * 6f), 0, 5);
            float t = Math.Clamp((cx - minX) / spanX, 0f, 1f);
            float brightness = 0.35f + 0.65f * t;
            var baseColor = RowPalette[row];
            frame[i] = new LinearRgba(
                baseColor.R * brightness,
                baseColor.G * brightness,
                baseColor.B * brightness,
                1f);
        }

        return frame;
    }

    public CalibrationDiff BuildDiff()
    {
        lock (_gate)
        {
            var added = new List<CalibrationDiffAdded>();
            var remapped = new List<CalibrationDiffRemapped>();
            var unlitRef = new List<CalibrationDiffUnlitRef>();

            foreach (var pair in _recordedByOffset.OrderBy(p => p.Key))
            {
                int offset = pair.Key;
                var entry = pair.Value;
                if (!_refOffsetToKey.TryGetValue(offset, out string? expectedKey))
                {
                    added.Add(new CalibrationDiffAdded(offset, entry.Label, entry.KeyId));
                }
                else
                {
                    string actualComparable = entry.KeyId ?? entry.Label;
                    if (!string.Equals(expectedKey, actualComparable, StringComparison.OrdinalIgnoreCase))
                    {
                        remapped.Add(new CalibrationDiffRemapped(offset, expectedKey, entry.Label, entry.KeyId));
                    }
                }
            }

            foreach (int offset in _skippedOffsets.OrderBy(x => x))
            {
                if (_refOffsetToKey.TryGetValue(offset, out string? expectedKey))
                {
                    unlitRef.Add(new CalibrationDiffUnlitRef(offset, expectedKey));
                }
            }

            return new CalibrationDiff(added, remapped, unlitRef, _unlitKeys.ToArray());
        }
    }

    public (string FileName, string Markdown, CalibrationDiff Diff) ExportReport(
        CalibrationDeviceContext context,
        string? note)
    {
        CalibrationDiff diff = BuildDiff();
        string fileName = KeyCalibrationFileNaming.BuildFileName(context.DmiBoard, context.SystemModel, context.VidPid);

        KeyCalibrationMode mode;
        Dictionary<string, int> kvMap;
        CalibrationVerifyEntry[] verifyResults;
        lock (_gate)
        {
            mode = _mode;
            verifyResults = _verifyResults.ToArray();
            kvMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _recordedByOffset.OrderBy(p => p.Key))
            {
                string name = pair.Value.KeyId ?? pair.Value.Label;
                if (!usedNames.Add(name)) name = $"{name} (offset={pair.Key})";
                kvMap.TryAdd(name, pair.Key);
            }
            foreach (var item in verifyResults)
            {
                if (item.Verdict != "ok") continue;
                string name = item.ActualLabel ?? item.ExpectedKeyId ?? item.Input;
                if (!usedNames.Add(name)) name = $"{name} (offset={item.Offset})";
                kvMap.TryAdd(name, item.Offset);
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("# TopLapRGB 键位校准 / 未知槽位上报");
        sb.AppendLine();
        sb.AppendLine($"- 时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- 模式：`{mode.ToString().ToLowerInvariant()}`");
        sb.AppendLine($"- DMI 主板：`{context.DmiBoard ?? "unknown"}`");
        sb.AppendLine($"- 系统型号：`{context.SystemModel ?? "unknown"}`");
        sb.AppendLine($"- BIOS 版本：`{context.BiosVersion ?? "unknown"}`");
        sb.AppendLine($"- VID:PID：`{context.VidPid ?? "unknown"}`");
        sb.AppendLine($"- usage_page：`{context.UsagePage ?? "unknown"}`");
        sb.AppendLine($"- FW 版本：`{context.FirmwareVersion ?? "unknown"}`");
        sb.AppendLine($"- 建议文件名：`{fileName}`");
        sb.AppendLine($"- 备注：{(string.IsNullOrWhiteSpace(note) ? "（无）" : note.Trim())}");
        sb.AppendLine();
        sb.AppendLine("## 差异摘要");
        sb.AppendLine();
        sb.AppendLine($"- 新增（added）：{diff.Added.Count}");
        sb.AppendLine($"- 重映射（remapped）：{diff.Remapped.Count}");
        sb.AppendLine($"- 参考存在但未亮（unlitRef）：{diff.UnlitRef.Count}");
        sb.AppendLine($"- 补报未亮物理键（unlitKeys）：{diff.UnlitKeys.Count}");
        if (verifyResults.Length > 0)
            sb.AppendLine($"- 指定键验证：{verifyResults.Length} 项（正确 {verifyResults.Count(v => v.Verdict == "ok")} / 错误 {verifyResults.Count(v => v.Verdict == "wrong")} / 跳过 {verifyResults.Count(v => v.Verdict == "skip")}）");
        sb.AppendLine();

        if (diff.Added.Count > 0)
        {
            sb.AppendLine("### Added");
            foreach (var item in diff.Added) sb.AppendLine($"- `offset={item.Offset}` → `{item.Label}`");
            sb.AppendLine();
        }
        if (diff.Remapped.Count > 0)
        {
            sb.AppendLine("### Remapped");
            foreach (var item in diff.Remapped) sb.AppendLine($"- `offset={item.Offset}` 期望 `{item.ExpectedKeyId}`，实测 `{item.ActualLabel}`");
            sb.AppendLine();
        }
        if (diff.UnlitRef.Count > 0)
        {
            sb.AppendLine("### Unlit Reference Slots");
            foreach (var item in diff.UnlitRef) sb.AppendLine($"- `offset={item.Offset}`（参考 `{item.ExpectedKeyId}`）");
            sb.AppendLine();
        }
        if (diff.UnlitKeys.Count > 0)
        {
            sb.AppendLine("### Unlit Physical Keys");
            foreach (var item in diff.UnlitKeys)
                sb.AppendLine($"- `{item.Label}` (`vk=0x{item.Vk:X2}`, `ext={(item.Extended ? 1 : 0)}`, `sc=0x{item.MakeCode:X2}`)");
            sb.AppendLine();
        }

        if (verifyResults.Length > 0)
        {
            sb.AppendLine("## 指定键验证");
            sb.AppendLine();
            sb.AppendLine("| 输入 | offset | 参考键 | 判定 | 实际亮起 |");
            sb.AppendLine("| --- | --- | --- | --- | --- |");
            foreach (var item in verifyResults)
            {
                string verdict = item.Verdict switch
                {
                    "ok" => "正确",
                    "wrong" => "错误",
                    _ => "跳过",
                };
                sb.AppendLine($"| `{item.Input}` | {item.Offset} | `{item.ExpectedKeyId ?? "-"}` | {verdict} | `{item.ActualLabel ?? "-"}` |");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## 实测键值对");
        sb.AppendLine();
        sb.AppendLine("```text");
        if (kvMap.Count == 0)
        {
            sb.AppendLine("(未记录任何键位)");
        }
        else
        {
            foreach (var (key, offset) in kvMap.OrderBy(p => p.Value))
                sb.AppendLine($"{key} = {offset}");
        }
        sb.AppendLine("```");
        sb.AppendLine();

        return (fileName, sb.ToString().Replace("\r\n", "\n"), diff);
    }

    private void ResetProgressLocked()
    {
        _index = 0;
        _capturePaused = false;
        ClearVerifyTargetLocked();
        _verifyResults.Clear();
        _recordedByOffset.Clear();
        _skippedOffsets.Clear();
        _recent.Clear();
        _unlitKeys.Clear();
        _unlitSet.Clear();
    }

    private void ClearVerifyTargetLocked()
    {
        _verifyInput = null;
        _verifyOffset = null;
        _verifyExpectedKeyId = null;
        _verifyError = null;
    }

    private List<int> BuildSlotsLocked(KeyCalibrationMode mode)
    {
        var slots = new List<int>();
        for (int offset = _rawFirstSlotOffset; offset + 2 < _rawFrameSize; offset += _rawSlotStride)
        {
            if (mode == KeyCalibrationMode.Unknown)
            {
                if (_refOffsetToKey.ContainsKey(offset) || _refMirrorOffsets.Contains(offset))
                    continue;
            }
            slots.Add(offset);
        }
        return slots;
    }

    private void RecordEntryLocked(CalibrationRecentEntry entry)
    {
        _recordedByOffset[entry.Offset] = entry;
        _skippedOffsets.Remove(entry.Offset);
        _recent.Insert(0, entry);
        if (_recent.Count > 3) _recent.RemoveRange(3, _recent.Count - 3);
    }

    private void AdvanceLocked()
    {
        if (_index + 1 < _slots.Count)
        {
            _index++;
        }
        else
        {
            _index = _slots.Count;
            _phase = KeyCalibrationPhase.UnlitCapture;
        }
    }

    private CalibrationEventSnapshot BuildSnapshotLocked() =>
        new(
            Phase: _phase,
            Mode: _mode,
            Index: _index,
            Total: _slots.Count,
            CurrentOffset: _phase == KeyCalibrationPhase.Sweep && _index < _slots.Count ? _slots[_index] : null,
            CapturePaused: _capturePaused,
            CapturedCount: _recordedByOffset.Count,
            Recent: _recent.ToArray(),
            UnlitKeys: _unlitKeys.ToArray(),
            VerifyInput: _verifyInput,
            VerifyOffset: _verifyOffset,
            VerifyExpectedKeyId: _verifyExpectedKeyId,
            VerifyError: _verifyError,
            VerifyResults: _verifyResults.ToArray());

    private static Dictionary<int, string> BuildOffsetToKeyMap(IReadOnlyDictionary<string, int> keyMap)
    {
        var reverse = new Dictionary<int, string>();
        foreach (var (key, offset) in keyMap)
        {
            reverse.TryAdd(offset, key);
        }
        return reverse;
    }
}
