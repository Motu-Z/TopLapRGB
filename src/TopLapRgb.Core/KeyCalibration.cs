using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TopLapRgb.Core;

public enum KeyCalibrationPhase
{
    Idle,
    ColorCheck,
    Verify,
    Sweep,
    UnlitCapture,
    Result,
}

public enum KeyCalibrationMode
{
    Check,
    Unknown,
    All,
    Layout,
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

public sealed record CalibrationConflict(
    string Kind,
    int? Offset,
    string? ExpectedKeyId,
    string? ActualKeyId,
    string Detail);

public sealed record CalibrationUnlitKey(string KeyId, string Label, int? Offset);

public sealed record CalibrationExportResult(
    string FileName,
    string Markdown,
    CalibrationDiff Diff,
    string LayoutPatchJson,
    string CalibrationJson);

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
    IReadOnlyList<CalibrationVerifyEntry> VerifyResults = null!,
    string? LayoutId = null,
    string? LayoutName = null,
    string? CurrentKeyId = null,
    string? CurrentKeyLabel = null,
    IReadOnlyDictionary<string, int>? KeyOverrides = null,
    IReadOnlyList<CalibrationConflict>? Conflicts = null,
    IReadOnlyList<CalibrationUnlitKey>? UnlitLayoutKeys = null,
    IReadOnlyDictionary<string, int>? LocalOverrides = null);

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

    public static string BuildSanitizedFileName(string? layoutId, string? vidPid)
    {
        string layout = SanitizeBoardName(string.IsNullOrWhiteSpace(layoutId) ? "Unknown" : layoutId);
        if (string.IsNullOrWhiteSpace(vidPid))
            return $"TopLapRgb-KeySlots-{layout}.md";
        string vp = SanitizeBoardName(vidPid.Replace(':', '_'));
        return $"TopLapRgb-KeySlots-{layout}-{vp}.md";
    }
}

/// <summary>纯函数按键映射：Set 1 扫描码 → 规范 keyId。不依赖任何平台 API。</summary>
public static class KeyCalibrationKeyMapper
{
    public static string? ToKeyId(ushort makeCode, bool extended, bool e1 = false) =>
        ScanCodeMap.ScanCodeToKeyId(makeCode, extended, e1);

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

        if (stride <= 0 || frameSize <= 0)
        {
            error = $"步长或帧长度无效（stride={stride}，frameSize={frameSize}）";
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
    private int _rawFrameSize;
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
    private readonly HashSet<(int Vk, bool Extended, ushort MakeCode, string? KeyId)> _unlitSet = new();

    private readonly List<CalibrationVerifyEntry> _verifyResults = new();
    private readonly Dictionary<int, List<int>> _detectedMirrors = new();
    private int _lastKeyMakeCode = -1;
    private bool _lastKeyExtended;
    private int _lastKeyOffset = -1;
    private string? _verifyInput;
    private int? _verifyOffset;
    private string? _verifyExpectedKeyId;
    private string? _verifyError;
    private string? _verifyTargetKeyId;

    private KeyboardLayout? _layout;
    private List<LedPoint> _layoutKeys = new();
    private readonly Dictionary<string, int> _keyOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _diffOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CalibrationConflict> _conflicts = new();
    private readonly Dictionary<string, CalibrationUnlitKey> _unlitLayoutKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<int>> _confirmedByKey = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, int> _localOverrides = new(StringComparer.OrdinalIgnoreCase);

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

    public static IReadOnlyList<LedPoint> OrderLayoutKeys(KeyboardLayout layout) =>
        layout.Leds
            .OrderBy(l => l.Y)
            .ThenBy(l => l.X)
            .ThenBy(l => l.Index)
            .ToArray();

    public CalibrationEventSnapshot Start(
        KeyCalibrationMode mode,
        IRawSlotTestable rawTarget,
        KeyboardLayout? layout = null)
    {
        ArgumentNullException.ThrowIfNull(rawTarget);
        lock (_gate)
        {
            _rawFrameSize = rawTarget.RawFrameSize;
            _rawSlotStride = rawTarget.RawSlotStride;
            _rawFirstSlotOffset = rawTarget.RawFirstSlotOffset;
            _layout = layout;
            _layoutKeys = layout == null ? new List<LedPoint>() : OrderLayoutKeys(layout).ToList();
            _refKeyMap = layout != null
                ? new Dictionary<string, int>(rawTarget.GetKeyMapForLayout(layout), StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, int>(rawTarget.GetReferenceKeyMap(), StringComparer.OrdinalIgnoreCase);
            _refOffsetToKey = BuildOffsetToKeyMap(_refKeyMap);
            _refMirrorOffsets = layout != null
                ? new HashSet<int>(rawTarget.GetMirrorOffsetsForLayout(layout))
                : new HashSet<int>(rawTarget.GetReferenceMirrorOffsets());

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
        int rawFrameSize,
        int rawSlotStride = 4,
        int rawFirstSlotOffset = 1,
        KeyboardLayout? layout = null)
    {
        lock (_gate)
        {
            _rawFrameSize = rawFrameSize;
            _rawSlotStride = rawSlotStride;
            _rawFirstSlotOffset = rawFirstSlotOffset;
            _layout = layout;
            _layoutKeys = layout == null ? new List<LedPoint>() : OrderLayoutKeys(layout).ToList();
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

    public CalibrationEventSnapshot SelectLayout(
        KeyboardLayout layout,
        IReadOnlyDictionary<string, int> refKeyMap,
        IReadOnlySet<int> mirrorOffsets)
    {
        ArgumentNullException.ThrowIfNull(layout);
        lock (_gate)
        {
            _layout = layout;
            _layoutKeys = OrderLayoutKeys(layout).ToList();
            _refKeyMap = new Dictionary<string, int>(refKeyMap, StringComparer.OrdinalIgnoreCase);
            _refOffsetToKey = BuildOffsetToKeyMap(_refKeyMap);
            _refMirrorOffsets = new HashSet<int>(mirrorOffsets);
            ResetProgressLocked();
            if (_phase != KeyCalibrationPhase.Idle)
            {
                _phase = KeyCalibrationPhase.ColorCheck;
                _mode = KeyCalibrationMode.Check;
                _slots.Clear();
            }
            _lastActivityUtc = _utcNow();
            _lastAdvanceUtc = DateTimeOffset.MinValue;
            return BuildSnapshotLocked();
        }
    }

    public void UpdateReferenceMap(
        IReadOnlyDictionary<string, int> refKeyMap,
        IReadOnlySet<int> mirrorOffsets)
    {
        lock (_gate)
        {
            _refKeyMap = new Dictionary<string, int>(refKeyMap, StringComparer.OrdinalIgnoreCase);
            _refOffsetToKey = BuildOffsetToKeyMap(_refKeyMap);
            _refMirrorOffsets = new HashSet<int>(mirrorOffsets);
        }
    }

    public void SetLocalOverrides(IReadOnlyDictionary<string, int>? overrides)
    {
        lock (_gate)
        {
            _localOverrides = overrides == null
                ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, int>(overrides, StringComparer.OrdinalIgnoreCase);
        }
    }

    public IReadOnlyDictionary<string, int> BuildKeyOverrides()
    {
        lock (_gate) return new Dictionary<string, int>(_keyOverrides, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>清空本次会话确认的键位覆盖与槽位冲突，恢复默认映射时调用。</summary>
    public void ClearKeyOverrides()
    {
        lock (_gate)
        {
            _keyOverrides.Clear();
            _confirmedByKey.Clear();
            _conflicts.RemoveAll(c => c.Kind == "slot_conflict");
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
            bool numeric = int.TryParse((input ?? string.Empty).Trim(), out _);
            _verifyOffset = offset;
            _verifyExpectedKeyId = expected;
            _verifyTargetKeyId = numeric ? null : expected;
            _lastActivityUtc = _utcNow();
            return BuildSnapshotLocked();
        }
    }

    /// <summary>按槽位步长移动候选槽位；已选中键名时保留该键作为预期目标。</summary>
    public CalibrationEventSnapshot StepVerifyTarget(int delta)
    {
        lock (_gate)
        {
            if (_phase != KeyCalibrationPhase.Verify)
            {
                _verifyError = "当前未处于验证模式";
                return BuildSnapshotLocked();
            }
            int baseOffset = _verifyOffset ?? -1;
            if (baseOffset < 0 && _verifyTargetKeyId != null && _refKeyMap.TryGetValue(_verifyTargetKeyId, out int mapped))
                baseOffset = mapped;
            if (baseOffset < 0)
            {
                _verifyError = "请先选择按键或输入槽位";
                return BuildSnapshotLocked();
            }
            if (delta == 0) delta = 1;
            int next = baseOffset + delta * _rawSlotStride;
            if (!IsAlignedOffset(next))
            {
                _verifyError = "候选槽位已超出有效范围";
                return BuildSnapshotLocked();
            }
            _verifyOffset = next;
            _verifyError = null;
            if (_verifyTargetKeyId != null)
            {
                _verifyExpectedKeyId = _verifyTargetKeyId;
            }
            else
            {
                _verifyExpectedKeyId = _refOffsetToKey.TryGetValue(next, out string? key) ? key : null;
            }
            _lastActivityUtc = _utcNow();
            return BuildSnapshotLocked();
        }
    }

    /// <summary>为当前选中的按键输入候选槽位；未选中按键时按槽位直接解析。</summary>
    public CalibrationEventSnapshot ResolveVerifyCandidate(string slotInput)
    {
        lock (_gate)
        {
            if (_phase != KeyCalibrationPhase.Verify)
            {
                _verifyError = "当前未处于验证模式";
                return BuildSnapshotLocked();
            }
            string? targetKey = _verifyTargetKeyId;
            string trimmed = (slotInput ?? string.Empty).Trim();
            if (!int.TryParse(trimmed, out int offset) || !IsAlignedOffset(offset))
            {
                _verifyError = $"候选槽位须为 {_rawFirstSlotOffset} 起、步长 {_rawSlotStride} 的槽位（最大 {_rawFrameSize - 3}）";
                return BuildSnapshotLocked();
            }
            _verifyOffset = offset;
            _verifyError = null;
            _verifyInput = targetKey ?? trimmed;
            if (targetKey != null)
            {
                _verifyExpectedKeyId = targetKey;
            }
            else
            {
                _verifyExpectedKeyId = _refOffsetToKey.TryGetValue(offset, out string? key) ? key : null;
            }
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
                    string? targetKey = _verifyTargetKeyId ?? _verifyExpectedKeyId;
                    string? actual = string.IsNullOrWhiteSpace(actualLabel) ? null : actualLabel.Trim();
                    _verifyResults.Add(new CalibrationVerifyEntry(
                        _verifyInput ?? string.Empty,
                        offset,
                        v,
                        _verifyExpectedKeyId,
                        actual));
                    if (v == "ok")
                    {
                        if (!string.IsNullOrWhiteSpace(targetKey)) RecordOverrideLocked(targetKey, offset);
                        if (!string.IsNullOrWhiteSpace(targetKey)) _unlitLayoutKeys.Remove(targetKey);
                    }
                    else if (v == "wrong")
                    {
                        if (!string.IsNullOrWhiteSpace(targetKey) && !string.IsNullOrWhiteSpace(actual)
                            && !string.Equals(targetKey, actual, StringComparison.OrdinalIgnoreCase))
                        {
                            AddConflictLocked("slot_conflict", offset, targetKey, actual,
                                $"槽位 {offset} 期望 {targetKey}，实际亮起 {actual}");
                        }
                        if (!string.IsNullOrWhiteSpace(actual))
                        {
                            RecordOverrideLocked(actual, offset, diff: true);
                            _unlitLayoutKeys.Remove(actual);
                        }
                    }
                    else if (v == "skip" && !string.IsNullOrWhiteSpace(targetKey))
                    {
                        AddUnlitLayoutKeyLocked(targetKey, targetKey, offset);
                    }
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
            if (_slots.Count > 0) _phase = KeyCalibrationPhase.Sweep;
            else _phase = _mode == KeyCalibrationMode.Layout ? KeyCalibrationPhase.Result : KeyCalibrationPhase.UnlitCapture;
            _lastActivityUtc = _utcNow();
            _lastAdvanceUtc = _lastActivityUtc;
            return BuildSnapshotLocked();
        }
    }

    /// <summary>逐键校准：确认当前按键在其槽位正常点亮。</summary>
    public CalibrationEventSnapshot ConfirmLayoutKey()
    {
        lock (_gate)
        {
            if (_phase != KeyCalibrationPhase.Sweep || _mode != KeyCalibrationMode.Layout || _index >= _slots.Count)
                return BuildSnapshotLocked();
            int offset = _slots[_index];
            string? keyId = CurrentLayoutKeyIdLocked();
            string? label = CurrentLayoutKeyLabelLocked();
            if (offset >= 0 && !string.IsNullOrWhiteSpace(keyId))
            {
                RecordOverrideLocked(keyId, offset);
                _unlitLayoutKeys.Remove(keyId);
                RecordEntryLocked(new CalibrationRecentEntry(offset, label ?? keyId, keyId));
            }
            else if (!string.IsNullOrWhiteSpace(keyId))
            {
                AddUnlitLayoutKeyLocked(keyId, label ?? keyId, null);
            }
            ClearLastKeyLocked();
            _lastActivityUtc = _utcNow();
            _lastAdvanceUtc = _lastActivityUtc;
            AdvanceLocked();
            return BuildSnapshotLocked();
        }
    }

    /// <summary>逐键校准：当前槽位亮起了其他按键，记录冲突并绑定实际按键。</summary>
    public CalibrationEventSnapshot RecordLayoutWrong(string actualKeyId)
    {
        lock (_gate)
        {
            if (_phase != KeyCalibrationPhase.Sweep || _mode != KeyCalibrationMode.Layout || _index >= _slots.Count)
                return BuildSnapshotLocked();
            string actual = (actualKeyId ?? string.Empty).Trim();
            if (actual.Length == 0) return BuildSnapshotLocked();
            int offset = _slots[_index];
            string? expectedKey = CurrentLayoutKeyIdLocked();
            if (offset >= 0)
            {
                if (!string.IsNullOrWhiteSpace(expectedKey)
                    && !string.Equals(expectedKey, actual, StringComparison.OrdinalIgnoreCase))
                {
                    AddConflictLocked("slot_conflict", offset, expectedKey, actual,
                        $"槽位 {offset} 期望 {expectedKey}，实际亮起 {actual}");
                }
                RecordOverrideLocked(actual, offset, diff: true);
                _unlitLayoutKeys.Remove(actual);
                RecordEntryLocked(new CalibrationRecentEntry(offset, actual, actual));
            }
            else if (!string.IsNullOrWhiteSpace(expectedKey))
            {
                AddUnlitLayoutKeyLocked(expectedKey, CurrentLayoutKeyLabelLocked() ?? expectedKey, null);
            }
            ClearLastKeyLocked();
            _lastActivityUtc = _utcNow();
            _lastAdvanceUtc = _lastActivityUtc;
            AdvanceLocked();
            return BuildSnapshotLocked();
        }
    }

    /// <summary>逐键校准：当前按键未亮，记为未亮键并前进。</summary>
    public CalibrationEventSnapshot RecordLayoutUnlit()
    {
        lock (_gate)
        {
            if (_phase != KeyCalibrationPhase.Sweep || _mode != KeyCalibrationMode.Layout || _index >= _slots.Count)
                return BuildSnapshotLocked();
            int offset = _slots[_index];
            string? keyId = CurrentLayoutKeyIdLocked();
            string? label = CurrentLayoutKeyLabelLocked();
            if (!string.IsNullOrWhiteSpace(keyId))
                AddUnlitLayoutKeyLocked(keyId, label ?? keyId, offset >= 0 ? offset : null);
            if (offset >= 0) _skippedOffsets.Add(offset);
            ClearLastKeyLocked();
            _lastActivityUtc = _utcNow();
            _lastAdvanceUtc = _lastActivityUtc;
            AdvanceLocked();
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
            if (_mode == KeyCalibrationMode.Layout)
            {
                string? keyId = CurrentLayoutKeyIdLocked();
                if (!string.IsNullOrWhiteSpace(keyId))
                    AddUnlitLayoutKeyLocked(keyId, CurrentLayoutKeyLabelLocked() ?? keyId, offset >= 0 ? offset : null);
            }
            if (offset >= 0)
            {
                _recordedByOffset.Remove(offset);
                _skippedOffsets.Add(offset);
            }
            ClearLastKeyLocked();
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
            if (_phase == KeyCalibrationPhase.Result && _mode == KeyCalibrationMode.Layout && _slots.Count > 0)
            {
                _phase = KeyCalibrationPhase.Sweep;
                _index = Math.Max(0, _slots.Count - 1);
            }
            else if (_phase == KeyCalibrationPhase.UnlitCapture && _slots.Count > 0)
            {
                _phase = KeyCalibrationPhase.Sweep;
                _index = Math.Max(0, _slots.Count - 1);
            }
            else if (_phase == KeyCalibrationPhase.Sweep && _index > 0)
            {
                _index--;
            }
            ClearLastKeyLocked();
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
            ClearLastKeyLocked();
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
            _unlitSet.Remove((item.Vk, item.Extended, item.MakeCode, item.KeyId));
            _lastActivityUtc = _utcNow();
            snapshot = BuildSnapshotLocked();
            return true;
        }
    }

    /// <summary>处理已去重的物理按键按下事件。返回 true 表示状态已变更并应推送 cal_event。</summary>
    public bool HandleRawKeyDown(int vk, bool extended, ushort makeCode, out CalibrationEventSnapshot? snapshot, bool e1 = false)
    {
        lock (_gate)
        {
            snapshot = null;
            if (_phase is KeyCalibrationPhase.Idle or KeyCalibrationPhase.ColorCheck or KeyCalibrationPhase.Verify) return false;
            if (_capturePaused) return false;

            DateTimeOffset now = _utcNow();
            _lastActivityUtc = now;

            string? keyId = KeyCalibrationKeyMapper.ToKeyId(makeCode, extended, e1);
            string label = KeyCalibrationKeyMapper.DescribeKey(vk, extended, makeCode, keyId);

            if (_phase == KeyCalibrationPhase.UnlitCapture)
            {
                var pressKey = (vk, extended, makeCode, keyId);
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
                if (_mode == KeyCalibrationMode.Layout)
                {
                    string? expectedKey = CurrentLayoutKeyIdLocked();
                    if (offset >= 0)
                    {
                        if (!string.IsNullOrWhiteSpace(expectedKey) && !string.IsNullOrWhiteSpace(keyId)
                            && string.Equals(expectedKey, keyId, StringComparison.OrdinalIgnoreCase))
                        {
                            RecordOverrideLocked(expectedKey, offset);
                            _unlitLayoutKeys.Remove(expectedKey);
                            RecordEntryLocked(new CalibrationRecentEntry(offset, label, keyId, vk, extended, makeCode));
                        }
                        else
                        {
                            string actual = string.IsNullOrWhiteSpace(keyId) ? label : keyId;
                            if (!string.IsNullOrWhiteSpace(expectedKey))
                            {
                                AddConflictLocked("slot_conflict", offset, expectedKey, actual,
                                    $"槽位 {offset} 期望 {expectedKey}，实际亮起 {actual}");
                            }
                            if (!string.IsNullOrWhiteSpace(keyId))
                            {
                                RecordOverrideLocked(keyId, offset, diff: true);
                                _unlitLayoutKeys.Remove(keyId);
                            }
                            RecordEntryLocked(new CalibrationRecentEntry(offset, label, keyId, vk, extended, makeCode));
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(expectedKey))
                    {
                        AddUnlitLayoutKeyLocked(expectedKey, CurrentLayoutKeyLabelLocked() ?? expectedKey, null);
                    }
                    _lastKeyMakeCode = makeCode;
                    _lastKeyExtended = extended;
                    _lastKeyOffset = offset;
                    _lastAdvanceUtc = now;
                    AdvanceLocked();
                    snapshot = BuildSnapshotLocked();
                    return true;
                }
                if (_lastKeyOffset >= 0 && _lastKeyMakeCode == makeCode
                    && _lastKeyExtended == extended && _lastKeyOffset != offset)
                {
                    RecordDetectedMirrorLocked(_lastKeyOffset, offset);
                }
                else
                {
                    var entry = new CalibrationRecentEntry(offset, label, keyId, vk, extended, makeCode);
                    RecordEntryLocked(entry);
                }
                _lastKeyMakeCode = makeCode;
                _lastKeyExtended = extended;
                _lastKeyOffset = offset;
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
        CalibrationExportResult result = ExportReportDetailed(context, note);
        return (result.FileName, result.Markdown, result.Diff);
    }

    public CalibrationExportResult ExportReportDetailed(
        CalibrationDeviceContext context,
        string? note,
        bool includeDiagnostics = false)
    {
        CalibrationDiff diff = BuildDiff();

        KeyCalibrationMode mode;
        int rawFrameSize;
        int rawSlotStride;
        int rawFirstSlotOffset;
        Dictionary<string, int> kvMap;
        CalibrationVerifyEntry[] verifyResults;
        Dictionary<int, int[]> detectedMirrors;
        Dictionary<int, int[]> layoutMirrors;
        int[] unmappedSlots;
        string? layoutId;
        string? layoutName;
        Dictionary<string, int> keyOverrides;
        Dictionary<string, int> diffOverrides;
        IReadOnlyList<CalibrationConflict> conflicts;
        CalibrationUnlitKey[] unlitLayoutKeys;
        lock (_gate)
        {
            mode = _mode;
            rawFrameSize = _rawFrameSize;
            rawSlotStride = _rawSlotStride;
            rawFirstSlotOffset = _rawFirstSlotOffset;
            verifyResults = _verifyResults.ToArray();
            detectedMirrors = _detectedMirrors.OrderBy(p => p.Key)
                .ToDictionary(p => p.Key, p => p.Value.ToArray());
            layoutMirrors = _layout == null
                ? new Dictionary<int, int[]>()
                : _layout.Mirrors.ToDictionary(p => p.Key, p => p.Value.ToArray());
            unmappedSlots = _skippedOffsets.OrderBy(x => x).ToArray();
            layoutId = _layout?.Id;
            layoutName = _layout?.Name;
            keyOverrides = new Dictionary<string, int>(_keyOverrides, StringComparer.OrdinalIgnoreCase);
            diffOverrides = new Dictionary<string, int>(_diffOverrides, StringComparer.OrdinalIgnoreCase);
            conflicts = BuildConflictsLocked();
            unlitLayoutKeys = _unlitLayoutKeys.Values.OrderBy(k => k.KeyId, StringComparer.OrdinalIgnoreCase).ToArray();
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

        string fileName = includeDiagnostics
            ? KeyCalibrationFileNaming.BuildFileName(context.DmiBoard, context.SystemModel, context.VidPid)
            : KeyCalibrationFileNaming.BuildSanitizedFileName(layoutId, context.VidPid);
        var sb = new StringBuilder();
        sb.AppendLine("# TopLapRGB 键位校准 / 未知槽位上报");
        sb.AppendLine();
        sb.AppendLine($"- 时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- 模式：`{mode.ToString().ToLowerInvariant()}`");
        if (!string.IsNullOrWhiteSpace(layoutId))
            sb.AppendLine($"- 布局：`{layoutId}`（{layoutName ?? layoutId}）");
        if (includeDiagnostics)
        {
            sb.AppendLine($"- DMI 主板：`{context.DmiBoard ?? "unknown"}`");
            sb.AppendLine($"- 系统型号：`{context.SystemModel ?? "unknown"}`");
            sb.AppendLine($"- BIOS 版本：`{context.BiosVersion ?? "unknown"}`");
        }
        else
        {
            sb.AppendLine("- 诊断信息：已省略（默认不导出主板 / 系统型号 / BIOS）");
        }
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
        if (keyOverrides.Count > 0) sb.AppendLine($"- 确认键位修正：{keyOverrides.Count}");
        if (conflicts.Count > 0) sb.AppendLine($"- 冲突 / 重复绑定：{conflicts.Count}");
        if (unlitLayoutKeys.Length > 0) sb.AppendLine($"- 布局未亮键：{unlitLayoutKeys.Length}");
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

        if (keyOverrides.Count > 0 || conflicts.Count > 0 || unlitLayoutKeys.Length > 0)
        {
            sb.AppendLine("## 布局校准结果");
            sb.AppendLine();
            foreach (var (key, offset) in keyOverrides.OrderBy(p => p.Value))
                sb.AppendLine($"- 确认修正：`{key}` → `{offset}`");
            foreach (var item in conflicts)
                sb.AppendLine($"- 冲突（`{item.Kind}`）：{item.Detail}");
            foreach (var item in unlitLayoutKeys)
                sb.AppendLine($"- 未亮键：`{item.KeyId}`（{item.Label}）");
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

        var slotOverrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in diff.Added.OrderBy(i => i.Offset))
        {
            string key = string.IsNullOrWhiteSpace(item.KeyId) ? item.Label : item.KeyId!;
            slotOverrides[key] = item.Offset;
        }
        foreach (var item in diff.Remapped.OrderBy(i => i.Offset))
        {
            string key = string.IsNullOrWhiteSpace(item.ActualKeyId) ? item.ActualLabel : item.ActualKeyId!;
            slotOverrides[key] = item.Offset;
        }
        foreach (var (key, offset) in diffOverrides)
            slotOverrides[key] = offset;
        var mirrors = new Dictionary<string, int[]>(StringComparer.Ordinal);
        foreach (var (source, targets) in layoutMirrors)
            mirrors[source.ToString(CultureInfo.InvariantCulture)] = targets.Distinct().ToArray();
        foreach (var (source, targets) in detectedMirrors)
        {
            string key = source.ToString(CultureInfo.InvariantCulture);
            mirrors[key] = mirrors.TryGetValue(key, out int[]? existing)
                ? existing.Concat(targets).Distinct().ToArray()
                : targets.Distinct().ToArray();
        }
        var boundKeys = new HashSet<string>(slotOverrides.Keys, StringComparer.OrdinalIgnoreCase);
        boundKeys.UnionWith(keyOverrides.Keys);
        var unlitList = new List<string>();
        foreach (var item in diff.UnlitKeys)
        {
            string key = string.IsNullOrWhiteSpace(item.KeyId) ? item.Label : item.KeyId!;
            if (!boundKeys.Contains(key)) unlitList.Add(key);
        }
        foreach (var item in unlitLayoutKeys)
        {
            if (!boundKeys.Contains(item.KeyId)) unlitList.Add(item.KeyId);
        }
        string[] unlitKeys = unlitList
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var patch = new CalibrationPatch
        {
            DmiBoard = includeDiagnostics ? context.DmiBoard : null,
            BiosVersion = includeDiagnostics ? context.BiosVersion : null,
            VidPid = context.VidPid,
            LayoutId = layoutId,
            LayoutName = layoutName,
            SlotOverrides = slotOverrides,
            Mirrors = mirrors,
            UnmappedSlots = unmappedSlots,
            UnlitKeys = unlitKeys,
        };
        string patchJson = JsonSerializer.Serialize(patch, CalibrationPatchJsonContext.Default.CalibrationPatch).TrimEnd();
        var package = new CalibrationPackage
        {
            Format = CalibrationPackageFormat.Id,
            Version = CalibrationPackageFormat.Version,
            Source = CalibrationPackageFormat.Source,
            Status = CalibrationPackageFormat.Status,
            LayoutId = layoutId,
            FrameSize = rawFrameSize,
            SlotStride = rawSlotStride,
            FirstSlotOffset = rawFirstSlotOffset,
            SlotOverrides = slotOverrides,
            UnlitKeys = unlitKeys,
            Diagnostics = includeDiagnostics
                ? new CalibrationDiagnostics
                {
                    DmiBoard = context.DmiBoard,
                    SystemModel = context.SystemModel,
                    BiosVersion = context.BiosVersion,
                }
                : null,
        };
        string calibrationJson = CalibrationPackageCodec.Serialize(package).TrimEnd();
        sb.AppendLine("## JSON Patch");
        sb.AppendLine();
        sb.AppendLine("```json");
        sb.AppendLine(patchJson);
        sb.AppendLine("```");

        return new CalibrationExportResult(fileName, sb.ToString().Replace("\r\n", "\n"), diff, patchJson, calibrationJson);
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
        _detectedMirrors.Clear();
        _keyOverrides.Clear();
        _diffOverrides.Clear();
        _conflicts.Clear();
        _unlitLayoutKeys.Clear();
        _confirmedByKey.Clear();
        ClearLastKeyLocked();
    }

    private void ClearLastKeyLocked()
    {
        _lastKeyMakeCode = -1;
        _lastKeyExtended = false;
        _lastKeyOffset = -1;
    }

    private void ClearVerifyTargetLocked()
    {
        _verifyInput = null;
        _verifyOffset = null;
        _verifyExpectedKeyId = null;
        _verifyError = null;
        _verifyTargetKeyId = null;
    }

    private bool IsAlignedOffset(int offset)
    {
        if (_rawSlotStride <= 0 || _rawFrameSize <= 0) return false;
        return offset >= _rawFirstSlotOffset
            && offset + 2 < _rawFrameSize
            && (offset - _rawFirstSlotOffset) % _rawSlotStride == 0;
    }

    private string? CurrentLayoutKeyIdLocked() =>
        _phase == KeyCalibrationPhase.Sweep && _mode == KeyCalibrationMode.Layout && _index < _layoutKeys.Count
            ? _layoutKeys[_index].Id
            : null;

    private string? CurrentLayoutKeyLabelLocked() =>
        _phase == KeyCalibrationPhase.Sweep && _mode == KeyCalibrationMode.Layout && _index < _layoutKeys.Count
            ? _layoutKeys[_index].Label
            : null;

    private void RecordOverrideLocked(string keyId, int offset, bool diff = false)
    {
        string clean = keyId.Trim();
        if (clean.Length == 0 || offset < 0) return;
        _keyOverrides[clean] = offset;
        _unlitLayoutKeys.Remove(clean);
        if (diff || !_refKeyMap.TryGetValue(clean, out int expected) || expected != offset)
            _diffOverrides[clean] = offset;
        if (!_confirmedByKey.TryGetValue(clean, out var offsets))
        {
            offsets = new HashSet<int>();
            _confirmedByKey[clean] = offsets;
        }
        offsets.Add(offset);
        if (offsets.Count > 1)
        {
            string detail = $"按键 {clean} 被确认到多个槽位：{string.Join(", ", offsets.OrderBy(x => x))}";
            AddConflictLocked("duplicate_binding", null, clean, null, detail);
        }
    }

    private void RecordDetectedMirrorLocked(int source, int target)
    {
        if (source < 0 || target < 0 || source == target) return;
        int root = source;
        foreach (var (knownSource, targets) in _detectedMirrors)
        {
            if (!targets.Contains(source)) continue;
            root = knownSource;
            break;
        }
        if (!_detectedMirrors.TryGetValue(root, out var list))
        {
            list = new List<int>();
            _detectedMirrors[root] = list;
        }
        if (!list.Contains(target)) list.Add(target);
    }

    private void AddUnlitLayoutKeyLocked(string keyId, string label, int? offset)
    {
        string clean = keyId.Trim();
        if (clean.Length == 0) return;
        if (_unlitLayoutKeys.TryGetValue(clean, out var existing))
        {
            if (existing.Offset != null || offset == null) return;
            offset = offset ?? existing.Offset;
            label = string.IsNullOrWhiteSpace(label) ? existing.Label : label;
        }
        _unlitLayoutKeys[clean] = new CalibrationUnlitKey(clean, string.IsNullOrWhiteSpace(label) ? clean : label, offset);
    }

    private void AddConflictLocked(string kind, int? offset, string? expectedKeyId, string? actualKeyId, string detail)
    {
        foreach (var existing in _conflicts)
        {
            if (existing.Kind == kind && existing.Offset == offset
                && string.Equals(existing.ExpectedKeyId, expectedKeyId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.ActualKeyId, actualKeyId, StringComparison.OrdinalIgnoreCase))
                return;
        }
        _conflicts.Add(new CalibrationConflict(kind, offset, expectedKeyId, actualKeyId, detail));
    }

    private IReadOnlyList<CalibrationConflict> BuildConflictsLocked()
    {
        var list = new List<CalibrationConflict>(_conflicts);
        var layoutIds = _layout == null
            ? null
            : new HashSet<string>(_layout.Leds.Select(l => l.Id), StringComparer.OrdinalIgnoreCase);
        var effective = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, offset) in _refKeyMap)
        {
            if (layoutIds == null || layoutIds.Contains(key)) effective[key] = offset;
        }
        foreach (var (key, offset) in _keyOverrides) effective[key] = offset;

        var byOffset = new Dictionary<int, List<string>>();
        foreach (var (key, offset) in effective)
        {
            if (!byOffset.TryGetValue(offset, out var keys))
            {
                keys = new List<string>();
                byOffset[offset] = keys;
            }
            keys.Add(key);
        }
        foreach (var (offset, keys) in byOffset.OrderBy(p => p.Key))
        {
            if (keys.Count <= 1) continue;
            bool involvesOverride = keys.Any(k => _keyOverrides.ContainsKey(k))
                || keys.Any(k => _confirmedByKey.ContainsKey(k));
            if (!involvesOverride) continue;
            string detail = $"槽位 {offset} 被多个按键重复绑定：{string.Join(" / ", keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))}";
            AddConflictToList(list, "duplicate_binding", offset, keys[0], keys[1], detail);
        }
        foreach (var (key, offsets) in _confirmedByKey.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (offsets.Count <= 1) continue;
            string detail = $"按键 {key} 被确认到多个槽位：{string.Join(", ", offsets.OrderBy(x => x))}";
            AddConflictToList(list, "duplicate_binding", null, key, null, detail);
        }
        return list;
    }

    private static void AddConflictToList(List<CalibrationConflict> list, string kind, int? offset,
        string? expectedKeyId, string? actualKeyId, string detail)
    {
        foreach (var existing in list)
        {
            if (existing.Kind == kind && existing.Offset == offset
                && string.Equals(existing.ExpectedKeyId, expectedKeyId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(existing.ActualKeyId, actualKeyId, StringComparison.OrdinalIgnoreCase))
                return;
        }
        list.Add(new CalibrationConflict(kind, offset, expectedKeyId, actualKeyId, detail));
    }

    private List<int> BuildSlotsLocked(KeyCalibrationMode mode)
    {
        var slots = new List<int>();
        if (_rawSlotStride <= 0 || _rawFrameSize <= 0) return slots;
        if (mode == KeyCalibrationMode.Layout)
        {
            if (_layout == null) return slots;
            if (_layoutKeys.Count == 0) _layoutKeys = OrderLayoutKeys(_layout).ToList();
            foreach (var key in _layoutKeys)
            {
                slots.Add(_refKeyMap.TryGetValue(key.Id, out int offset) ? offset : -1);
            }
            return slots;
        }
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
            _phase = _mode == KeyCalibrationMode.Layout
                ? KeyCalibrationPhase.Result
                : KeyCalibrationPhase.UnlitCapture;
        }
    }

    private CalibrationEventSnapshot BuildSnapshotLocked()
    {
        int? currentOffset = null;
        if (_phase == KeyCalibrationPhase.Sweep && _index < _slots.Count && _slots[_index] >= 0)
            currentOffset = _slots[_index];
        return new(
            Phase: _phase,
            Mode: _mode,
            Index: _index,
            Total: _slots.Count,
            CurrentOffset: currentOffset,
            CapturePaused: _capturePaused,
            CapturedCount: _recordedByOffset.Count,
            Recent: _recent.ToArray(),
            UnlitKeys: _unlitKeys.ToArray(),
            VerifyInput: _verifyInput,
            VerifyOffset: _verifyOffset,
            VerifyExpectedKeyId: _verifyExpectedKeyId,
            VerifyError: _verifyError,
            VerifyResults: _verifyResults.ToArray(),
            LayoutId: _layout?.Id,
            LayoutName: _layout?.Name,
            CurrentKeyId: CurrentLayoutKeyIdLocked(),
            CurrentKeyLabel: CurrentLayoutKeyLabelLocked(),
            KeyOverrides: new Dictionary<string, int>(_keyOverrides, StringComparer.OrdinalIgnoreCase),
            Conflicts: BuildConflictsLocked(),
            UnlitLayoutKeys: _unlitLayoutKeys.Values.OrderBy(k => k.KeyId, StringComparer.OrdinalIgnoreCase).ToArray(),
            LocalOverrides: new Dictionary<string, int>(_localOverrides, StringComparer.OrdinalIgnoreCase));
    }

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

internal sealed class CalibrationPatch
{
    [JsonPropertyName("dmi_board")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DmiBoard { get; set; }
    [JsonPropertyName("bios_version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BiosVersion { get; set; }
    [JsonPropertyName("vid_pid")] public string? VidPid { get; set; }
    [JsonPropertyName("layout_id")] public string? LayoutId { get; set; }
    [JsonPropertyName("layout_name")] public string? LayoutName { get; set; }
    [JsonPropertyName("slot_overrides")] public Dictionary<string, int> SlotOverrides { get; set; } = new();
    [JsonPropertyName("mirrors")]
    [JsonConverter(typeof(MirrorMapJsonConverter))]
    public Dictionary<string, int[]> Mirrors { get; set; } = new();
    [JsonPropertyName("unmapped_slots")] public int[] UnmappedSlots { get; set; } = Array.Empty<int>();
    [JsonPropertyName("unlit_keys")] public string[] UnlitKeys { get; set; } = Array.Empty<string>();
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(CalibrationPatch))]
internal sealed partial class CalibrationPatchJsonContext : JsonSerializerContext;
