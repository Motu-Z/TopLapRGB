using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Rk;

/// <summary>布局键 id → R98 RGB 2.0 灯位编号（0..112）；校准覆盖以虚拟交错槽位的字节偏移（slot * 3）表示。</summary>
public static class RkKeyMap
{
    public const int SlotStride = 3;
    private const int FrameSize = RkProtocol.GameColorPayloadSize;
    private static readonly (string Id, int LedSlot)[] Entries =
    [
        ("Esc", 0), ("F1", 6), ("F2", 12), ("F3", 18), ("F4", 24), ("F5", 30), ("F6", 36),
        ("F7", 42), ("F8", 48), ("F9", 54), ("F10", 60), ("F11", 66), ("F12", 72),
        ("Del", 78), ("Insert", 90), ("PrtSc", 96), ("Tilde", 1), ("D1", 7), ("D2", 13),
        ("D3", 19), ("D4", 25), ("D5", 31), ("D6", 37), ("D7", 43), ("D8", 49), ("D9", 55),
        ("D0", 61), ("Minus", 67), ("Equal", 73), ("Backspace", 79), ("NumLock", 91),
        ("NumDiv", 97), ("NumMul", 103), ("NumMinus", 109), ("PgDn", 108), ("PgUp", 102),
        ("Tab", 2), ("Q", 8), ("W", 14), ("E", 20), ("R", 26), ("T", 32), ("Y", 38),
        ("U", 44), ("I", 50), ("O", 56), ("P", 62), ("BracketL", 68), ("BracketR", 74),
        ("Backslash", 80), ("Num7", 92), ("Num8", 98), ("Num9", 104), ("NumPlus", 110),
        ("CapsLock", 3), ("A", 9), ("S", 15), ("D", 21), ("F", 27), ("G", 33), ("H", 39),
        ("J", 45), ("K", 51), ("L", 57), ("Semicolon", 63), ("Quote", 69), ("Enter", 81),
        ("Num4", 93), ("Num5", 99), ("Num6", 105), ("ShiftL", 4), ("Z", 10), ("X", 16),
        ("C", 22), ("V", 28), ("B", 34), ("N", 40), ("M", 46), ("Comma", 52), ("Period", 58),
        ("Slash", 64), ("ShiftR", 82), ("Up", 88), ("Num1", 94), ("Num2", 100), ("Num3", 106),
        ("CtrlL", 5), ("WinL", 11), ("AltL", 17), ("Space", 35), ("AltR", 53), ("Fn", 59),
        ("CtrlR", 65), ("Left", 83), ("Down", 89), ("Right", 95), ("Num0", 101),
        ("NumDot", 107), ("NumEnter", 112),
    ];

    private static readonly Dictionary<string, int> ById = Build();

    public static IReadOnlyList<string> KeyIds { get; } = Entries.Select(e => e.Id).ToArray();

    private static Dictionary<string, int> Build()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, slot) in Entries) map[id] = slot;
        return map;
    }

    public static bool TryGetLedSlot(string? keyId, out int ledSlot)
    {
        ledSlot = -1;
        if (string.IsNullOrWhiteSpace(keyId)) return false;
        return ById.TryGetValue(keyId.Trim(), out ledSlot);
    }

    /// <summary>灯位在虚拟交错原始帧中的字节偏移（slot * 3）。</summary>
    public static bool TryGetSlotOffset(string? keyId, out int offset)
    {
        offset = -1;
        if (!TryGetLedSlot(keyId, out int slot)) return false;
        offset = slot * SlotStride;
        return true;
    }

    /// <summary>参考键表：布局键 id → 虚拟交错槽位字节偏移。</summary>
    public static IReadOnlyDictionary<string, int> BuildReferenceSlotMap()
    {
        var map = new Dictionary<string, int>(Entries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, slot) in Entries) map[id] = slot * SlotStride;
        return map;
    }

    public static int[] ForLayout(KeyboardLayout layout, IReadOnlyDictionary<string, int>? keyOverrides = null)
    {
        var clean = SanitizeOverrides(keyOverrides);
        var map = new int[layout.Leds.Length];
        for (int i = 0; i < map.Length; i++)
        {
            if (TryGetOverrideSlot(clean, layout.Leds[i].Id, out int overridden))
            {
                map[i] = overridden;
                continue;
            }
            map[i] = TryGetLedSlot(layout.Leds[i].Id, out int slot) ? slot : -1;
        }
        return map;
    }

    /// <summary>按布局生成参考键表（含校准覆盖），值为字节偏移。</summary>
    public static IReadOnlyDictionary<string, int> BuildKeyMap(KeyboardLayout layout, IReadOnlyDictionary<string, int>? keyOverrides = null)
    {
        var clean = SanitizeOverrides(keyOverrides);
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var led in layout.Leds)
        {
            if (TryGetOverrideSlot(clean, led.Id, out int overridden))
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
        foreach (var (rawId, offset) in keyOverrides)
        {
            string id = rawId?.Trim() ?? string.Empty;
            if (id.Length == 0) continue;
            if (!KeySlotValidation.IsValidSlotOffset(offset, FrameSize, SlotStride, 0)) continue;
            clean[id] = offset;
        }
        return clean;
    }

    private static bool TryGetOverrideSlot(IReadOnlyDictionary<string, int>? keyOverrides, string keyId, out int slot)
    {
        slot = -1;
        if (keyOverrides == null || !keyOverrides.TryGetValue(keyId, out int offset)) return false;
        if (!KeySlotValidation.IsValidSlotOffset(offset, FrameSize, SlotStride, 0)) return false;
        slot = offset / SlotStride;
        return true;
    }
}
