using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

public static class TongfangKeyMap
{
    private static readonly (string Id, int Offset)[] Entries =
    [
        ("Esc", 21), ("F1", 45), ("F2", 69), ("F3", 93), ("F4", 117), ("F5", 141), ("F6", 165),
        ("F7", 189), ("F8", 213), ("F9", 237), ("F10", 261), ("F11", 285), ("F12", 309),
        ("ScreenCapture", 333), ("PrtSc", 357), ("Del", 381), ("Home", 405), ("PgUp", 429), ("PgDn", 453), ("End", 477),
        ("Tilde", 17), ("D1", 41), ("D2", 65), ("D3", 89), ("D4", 113), ("D5", 137), ("D6", 161), ("D7", 185),
        ("D8", 209), ("D9", 233), ("D0", 257), ("Minus", 281), ("Equal", 305), ("Backspace", 353), ("NumLock", 377),
        ("NumDiv", 401), ("NumMul", 425), ("NumMinus", 449),
        ("Tab", 13), ("Q", 61), ("W", 85), ("E", 109), ("R", 133), ("T", 157), ("Y", 181), ("U", 205),
        ("I", 229), ("O", 253), ("P", 277), ("BracketL", 301), ("BracketR", 325), ("Enter", 345), ("Num7", 373),
        ("Num8", 397), ("Num9", 421), ("NumPlus", 445),
        ("CapsLock", 9), ("A", 57), ("S", 81), ("D", 105), ("F", 129), ("G", 153), ("H", 177), ("J", 201),
        ("K", 225), ("L", 249), ("Semicolon", 273), ("Quote", 297), ("Backslash", 349), ("Num4", 369),
        ("Num5", 393), ("Num6", 417),
        ("ShiftL", 5), ("ISO_Backslash", 53), ("Z", 77), ("X", 101), ("C", 125), ("V", 149), ("B", 173),
        ("N", 197), ("M", 221), ("Comma", 245), ("Period", 269), ("Slash", 293), ("ShiftR", 341),
        ("Num1", 365), ("Num2", 389), ("Num3", 413), ("NumEnter", 437),
        ("CtrlL", 1), ("Fn", 49), ("WinL", 73), ("AltL", 97), ("Space", 169), ("AltR", 241),
        ("Copilot", 289), ("Up", 337), ("Num0", 385), ("NumDot", 409),
        ("Left", 313), ("Down", 433), ("Right", 361),
        ("Menu", 265),
    ];

    private static readonly string[] BaselineIds = BuildIds();
    private static readonly Dictionary<string, int> BaselineOffsets = BuildOffsets();
    private static readonly Dictionary<int, int[]> EmptyMirrors = new();
    private static readonly TongfangSlotProfile BaselineProfile =
        new(BaselineOffsets, BaselineIds, EmptyMirrors, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyList<string> KeyIds => BaselineIds;

    public static int Count => Entries.Length;

    public static TongfangSlotProfile ForLayout(KeyboardLayout? layout, IReadOnlyDictionary<string, int>? keyOverrides = null)
    {
        if (layout == null && (keyOverrides == null || keyOverrides.Count == 0)) return BaselineProfile;
        var offsets = new Dictionary<string, int>(BaselineOffsets, StringComparer.OrdinalIgnoreCase);
        if (layout != null)
        {
            foreach (var (rawId, offset) in layout.SlotOverrides)
            {
                string id = rawId.Trim();
                if (id.Length > 0) offsets[id] = offset;
            }
            foreach (string rawId in layout.Unlit)
            {
                string id = rawId.Trim();
                if (id.Length == 0) continue;
                offsets.Remove(id);
            }
        }
        if (keyOverrides != null)
        {
            foreach (var (rawId, offset) in SanitizeOverrides(keyOverrides))
                offsets[rawId] = offset;
        }
        var unlit = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (layout != null)
        {
            foreach (string rawId in layout.Unlit)
            {
                string id = rawId.Trim();
                if (id.Length > 0) unlit.Add(id);
            }
        }
        var ids = new List<string>(offsets.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, _) in Entries)
        {
            if (offsets.ContainsKey(id) && seen.Add(id)) ids.Add(id);
        }
        if (layout != null)
        {
            foreach (string rawId in layout.SlotOverrides.Keys)
            {
                string id = rawId.Trim();
                if (id.Length > 0 && offsets.ContainsKey(id) && seen.Add(id)) ids.Add(id);
            }
        }
        if (keyOverrides != null)
        {
            foreach (string rawId in SanitizeOverrides(keyOverrides).Keys)
            {
                string id = rawId.Trim();
                if (id.Length > 0 && offsets.ContainsKey(id) && seen.Add(id)) ids.Add(id);
            }
        }
        var mirrors = new Dictionary<int, int[]>();
        if (layout != null)
        {
            foreach (var (source, targets) in layout.Mirrors)
                mirrors[source] = targets.ToArray();
        }
        return new TongfangSlotProfile(offsets, ids.ToArray(), mirrors, unlit);
    }

    public static IReadOnlyDictionary<string, int> BuildKeyMap(KeyboardLayout? layout, IReadOnlyDictionary<string, int>? keyOverrides = null)
    {
        var profile = ForLayout(layout, keyOverrides);
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string keyId in profile.KeyIds)
        {
            if (profile.TryGetOffset(keyId, out int offset)) map.TryAdd(keyId, offset);
        }
        return map;
    }

    public static bool TryGetOffset(string? keyId, out int offset)
    {
        offset = 0;
        if (string.IsNullOrWhiteSpace(keyId)) return false;
        return BaselineOffsets.TryGetValue(keyId.Trim(), out offset);
    }

    public static Dictionary<string, int> SanitizeOverrides(IReadOnlyDictionary<string, int>? keyOverrides)
    {
        var clean = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (keyOverrides == null) return clean;
        foreach (var (rawId, offset) in keyOverrides)
        {
            string id = rawId?.Trim() ?? string.Empty;
            if (id.Length == 0) continue;
            if (!KeySlotValidation.IsValidSlotOffset(offset, TongfangIds.FrameSize, 4, 1)) continue;
            clean[id] = offset;
        }
        return clean;
    }

    public static bool TryGetOffset(KeyboardLayout layout, string? keyId, out int offset) =>
        ForLayout(layout).TryGetOffset(keyId, out offset);

    internal static void SetKey(Span<byte> buffer, int offset, byte r, byte g, byte b) =>
        SetKey(buffer, offset, r, g, b, mirrorOffsets: null);

    internal static void SetKey(Span<byte> buffer, int offset, byte r, byte g, byte b, IReadOnlyList<int>? mirrorOffsets)
    {
        if (offset < 0 || offset + 2 >= buffer.Length) return;
        buffer[offset] = r;
        buffer[offset + 1] = g;
        buffer[offset + 2] = b;
        if (mirrorOffsets == null) return;
        foreach (int mirrorOffset in mirrorOffsets)
        {
            if (mirrorOffset < 0 || mirrorOffset + 2 >= buffer.Length) continue;
            buffer[mirrorOffset] = r;
            buffer[mirrorOffset + 1] = g;
            buffer[mirrorOffset + 2] = b;
        }
    }

    private static string[] BuildIds()
    {
        var ids = new string[Entries.Length];
        for (int i = 0; i < Entries.Length; i++) ids[i] = Entries[i].Id;
        return ids;
    }

    private static Dictionary<string, int> BuildOffsets()
    {
        var map = new Dictionary<string, int>(Entries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, offset) in Entries) map[id] = offset;
        return map;
    }
}

/// <summary>按布局 profile 叠加 slot_overrides / unlit 后的有效槽位表；mirrors 来自 profile JSON。</summary>
public sealed class TongfangSlotProfile
{
    private readonly Dictionary<string, int> _offsets;
    private readonly string[] _keyIds;
    private readonly Dictionary<int, int[]> _mirrors;
    private readonly HashSet<int> _mirrorTargets;
    private readonly HashSet<string> _unlit;

    internal TongfangSlotProfile(
        Dictionary<string, int> offsets,
        string[] keyIds,
        Dictionary<int, int[]> mirrors,
        HashSet<string> unlit)
    {
        _offsets = offsets;
        _keyIds = keyIds;
        _mirrors = mirrors;
        _unlit = unlit;
        _mirrorTargets = new HashSet<int>(mirrors.Values.SelectMany(t => t));
    }

    public IReadOnlyList<string> KeyIds => _keyIds;
    public IReadOnlyDictionary<int, int[]> Mirrors => _mirrors;
    public int Count => _keyIds.Length;

    public bool TryGetOffset(string? keyId, out int offset)
    {
        offset = 0;
        if (string.IsNullOrWhiteSpace(keyId)) return false;
        return _offsets.TryGetValue(keyId.Trim(), out offset);
    }

    public IReadOnlyList<int> MirrorOffsets(int offset) =>
        _mirrors.TryGetValue(offset, out int[]? targets) ? targets : Array.Empty<int>();

    public bool IsMirrorTarget(int offset) => _mirrorTargets.Contains(offset);

    public bool IsUnlit(string? keyId) => !string.IsNullOrWhiteSpace(keyId) && _unlit.Contains(keyId.Trim());
}
