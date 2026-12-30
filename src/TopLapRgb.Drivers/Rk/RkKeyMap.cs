using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Rk;

/// <summary>布局键 id → R98 RGB 2.0 灯位编号（KB.ini 的 Led 列，0..112）。</summary>
public static class RkKeyMap
{
    private static readonly (string Id, int LedSlot)[] Entries =
    [
        ("Esc", 0), ("F1", 6), ("F2", 12), ("F3", 18), ("F4", 24), ("F5", 30), ("F6", 36),
        ("F7", 42), ("F8", 48), ("F9", 54), ("F10", 60), ("F11", 66), ("F12", 72),
        ("Del", 78), ("Ins", 90), ("PrtSc", 96), ("Tilde", 1), ("D1", 7), ("D2", 13),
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

    /// <summary>按布局 LED 顺序返回各自对应的灯位编号；未映射为 -1。</summary>
    public static int[] ForLayout(KeyboardLayout layout)
    {
        var map = new int[layout.Leds.Length];
        for (int i = 0; i < map.Length; i++)
            map[i] = TryGetLedSlot(layout.Leds[i].Id, out int slot) ? slot : -1;
        return map;
    }
}
