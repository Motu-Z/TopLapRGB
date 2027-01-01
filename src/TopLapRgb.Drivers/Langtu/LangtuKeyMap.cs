using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Langtu;

/// <summary>布局键 id → T98 key_index（0..103，31/96 无键）。</summary>
public static class LangtuKeyMap
{
    private static readonly (string Id, int KeyIndex)[] Entries =
    [
        ("Pause", 0), ("ScrLk", 1), ("PrtSc", 2), ("F12", 3), ("F11", 4), ("F10", 5), ("F9", 6),
        ("F8", 7), ("F7", 8), ("F6", 9), ("F5", 10), ("F4", 11), ("F3", 12), ("F2", 13), ("F1", 14),
        ("Esc", 15), ("Tilde", 16), ("D1", 17), ("D2", 18), ("D3", 19), ("D4", 20), ("D5", 21),
        ("D6", 22), ("D7", 23), ("D8", 24), ("D9", 25), ("D0", 26), ("Minus", 27), ("Equal", 28),
        ("Backspace", 29), ("Insert", 30), ("PgUp", 32), ("NumLock", 33), ("NumDiv", 34),
        ("NumMul", 35), ("NumMinus", 36), ("NumPlus", 37), ("Num9", 38), ("Num8", 39), ("Num7", 40),
        ("PgDn", 41), ("End", 42), ("Del", 43), ("Backslash", 44), ("BracketR", 45), ("BracketL", 46),
        ("P", 47), ("O", 48), ("I", 49), ("U", 50), ("Y", 51), ("T", 52), ("R", 53), ("E", 54),
        ("W", 55), ("Q", 56), ("Tab", 57), ("CapsLock", 58), ("A", 59), ("S", 60), ("D", 61),
        ("F", 62), ("G", 63), ("H", 64), ("J", 65), ("K", 66), ("L", 67), ("Semicolon", 68),
        ("Quote", 69), ("Enter", 70), ("Num4", 71), ("Num5", 72), ("Num6", 73), ("NumEnter", 74),
        ("Num3", 75), ("Num2", 76), ("Num1", 77), ("Up", 78), ("ShiftL", 79), ("Slash", 80),
        ("Period", 81), ("Comma", 82), ("M", 83), ("N", 84), ("B", 85), ("V", 86), ("C", 87),
        ("X", 88), ("Z", 89), ("ShiftR", 90), ("CtrlL", 91), ("WinL", 92), ("AltL", 93),
        ("Space", 94), ("AltR", 95), ("Fn", 97), ("CtrlR", 98), ("Left", 99), ("Down", 100),
        ("Right", 101), ("Num0", 102), ("NumDot", 103),
    ];

    public const int SlotStride = 3;

    private static readonly Dictionary<string, int> ById = Build();

    public static IReadOnlyList<string> KeyIds { get; } = Entries.Select(e => e.Id).ToArray();

    private static Dictionary<string, int> Build()
    {
        var map = new Dictionary<string, int>(Entries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, index) in Entries) map[id] = index;
        return map;
    }

    public static bool TryGetKeyIndex(string? keyId, out int keyIndex)
    {
        keyIndex = -1;
        if (string.IsNullOrWhiteSpace(keyId)) return false;
        return ById.TryGetValue(keyId.Trim(), out keyIndex);
    }

    /// <summary>键位在原始 RGB 表中的字节偏移（key_index * 3）。</summary>
    public static bool TryGetSlotOffset(string? keyId, out int offset)
    {
        if (TryGetKeyIndex(keyId, out int keyIndex))
        {
            offset = keyIndex * SlotStride;
            return true;
        }
        offset = -1;
        return false;
    }

    /// <summary>参考键表：布局键 id → 原始槽位字节偏移。</summary>
    public static IReadOnlyDictionary<string, int> BuildReferenceSlotMap()
    {
        var map = new Dictionary<string, int>(Entries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, keyIndex) in Entries) map[id] = keyIndex * SlotStride;
        return map;
    }

    /// <summary>按布局 LED 顺序返回各自对应的 key_index；本机覆盖优先，未映射为 -1。</summary>
    public static int[] ForLayout(KeyboardLayout layout, IReadOnlyDictionary<string, int>? keyOverrides = null)
    {
        var clean = SanitizeOverrides(keyOverrides);
        var map = new int[layout.Leds.Length];
        for (int i = 0; i < map.Length; i++)
        {
            string id = layout.Leds[i].Id;
            if (TryGetOverrideKeyIndex(clean, id, out int overridden))
            {
                map[i] = overridden;
                continue;
            }
            map[i] = TryGetKeyIndex(id, out int index) ? index : -1;
        }
        return map;
    }

    /// <summary>按布局生成参考键表（含本机覆盖），值为字节偏移。</summary>
    public static IReadOnlyDictionary<string, int> BuildKeyMap(KeyboardLayout layout, IReadOnlyDictionary<string, int>? keyOverrides = null)
    {
        var clean = SanitizeOverrides(keyOverrides);
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var led in layout.Leds)
        {
            if (TryGetOverrideKeyIndex(clean, led.Id, out int overridden))
                map[led.Id] = overridden * SlotStride;
            else if (TryGetSlotOffset(led.Id, out int offset))
                map[led.Id] = offset;
        }
        return map;
    }

    public static Dictionary<string, int> SanitizeOverrides(IReadOnlyDictionary<string, int>? keyOverrides)
    {
        var clean = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (keyOverrides == null) return clean;
        int frameSize = LangtuProtocol.KeySlotCount * SlotStride;
        foreach (var (rawId, offset) in keyOverrides)
        {
            string id = rawId?.Trim() ?? string.Empty;
            if (id.Length == 0) continue;
            if (!KeySlotValidation.IsValidSlotOffset(offset, frameSize, SlotStride, 0)) continue;
            clean[id] = offset;
        }
        return clean;
    }

    private static bool TryGetOverrideKeyIndex(IReadOnlyDictionary<string, int>? keyOverrides, string keyId, out int keyIndex)
    {
        keyIndex = -1;
        if (keyOverrides == null || !keyOverrides.TryGetValue(keyId, out int offset)) return false;
        if (!KeySlotValidation.IsValidSlotOffset(offset, LangtuProtocol.KeySlotCount * SlotStride, SlotStride, 0)) return false;
        keyIndex = offset / SlotStride;
        return true;
    }
}
