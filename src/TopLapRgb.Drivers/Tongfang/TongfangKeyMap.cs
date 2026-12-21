namespace TopLapRgb.Drivers.Tongfang;

public static class TongfangKeyMap
{
    private static readonly (string Id, int Offset)[] Entries =
    [
        ("Esc", 21), ("F1", 45), ("F2", 69), ("F3", 93), ("F4", 117), ("F5", 141), ("F6", 165),
        ("F7", 189), ("F8", 213), ("F9", 237), ("F10", 261), ("F11", 285), ("F12", 309),
        ("FnLockCam", 333), ("PrtSc", 357), ("Del", 381), ("Home", 405), ("PgUp", 429), ("PgDn", 453), ("End", 477),
        ("Grave", 17), ("1", 41), ("2", 65), ("3", 89), ("4", 113), ("5", 137), ("6", 161), ("7", 185),
        ("8", 209), ("9", 233), ("0", 257), ("Minus", 281), ("Equals", 305), ("Backspace", 353), ("NumLock", 377),
        ("NumpadDiv", 401), ("NumpadMul", 425), ("NumpadMinus", 449),
        ("Tab", 13), ("Q", 61), ("W", 85), ("E", 109), ("R", 133), ("T", 157), ("Y", 181), ("U", 205),
        ("I", 229), ("O", 253), ("P", 277), ("BracketL", 301), ("BracketR", 325), ("Enter", 349), ("Numpad7", 373),
        ("Numpad8", 397), ("Numpad9", 421), ("NumpadPlus", 445),
        ("CapsLock", 9), ("A", 57), ("S", 81), ("D", 105), ("F", 129), ("G", 153), ("H", 177), ("J", 201),
        ("K", 225), ("L", 249), ("Semicolon", 273), ("Quote", 297), ("Backslash", 321), ("Numpad4", 369),
        ("Numpad5", 393), ("Numpad6", 417),
        ("ShiftL", 5), ("ISO_Backslash", 53), ("Z", 77), ("X", 101), ("C", 125), ("V", 149), ("B", 173),
        ("N", 197), ("M", 221), ("Comma", 245), ("Period", 269), ("Slash", 293), ("ShiftR", 341),
        ("Numpad1", 365), ("Numpad2", 389), ("Numpad3", 413), ("NumpadEnter", 437),
        ("CtrlL", 1), ("Fn", 49), ("Windows", 73), ("AltL", 97), ("Space", 169), ("AltGr", 241),
        ("CopilotKey", 289), ("ArrowUp", 337), ("Numpad0", 385), ("NumpadDecimal", 409),
        ("ArrowLeft", 313), ("ArrowDown", 433), ("ArrowRight", 361),
        ("Menu", 265),
        // TODO(GM5): tongfang-gm5-ansi-85 其余 3 键（Insert、ScrLk、CtrlR）待真机逐槽确认 hid_offset 后补齐。
    ];

    private static readonly Dictionary<string, int> ById = Build();

    public static IReadOnlyList<string> KeyIds => Entries.Select(e => e.Id).ToArray();

    public static int Count => Entries.Length;

    private static Dictionary<string, int> Build()
    {
        var map = new Dictionary<string, int>(Entries.Length * 2, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, offset) in Entries) map[id] = offset;
        // 布局 id 别名（tongfang-ansi-101 等布局命名）→ 参考表规范槽位
        for (int i = 0; i <= 9; i++)
        {
            map["D" + i] = map[i.ToString()];
            map["Num" + i] = map["Numpad" + i];
        }
        map["Tilde"] = map["Grave"];
        map["Equal"] = map["Equals"];
        map["NumDiv"] = map["NumpadDiv"];
        map["NumMul"] = map["NumpadMul"];
        map["NumMinus"] = map["NumpadMinus"];
        map["NumPlus"] = map["NumpadPlus"];
        map["NumDot"] = map["NumpadDecimal"];
        map["NumEnter"] = map["NumpadEnter"];
        map["WinL"] = map["Windows"];
        map["AltR"] = map["AltGr"];
        map["Copilot"] = map["CopilotKey"];
        map["Up"] = map["ArrowUp"];
        map["Down"] = map["ArrowDown"];
        map["Left"] = map["ArrowLeft"];
        map["Right"] = map["ArrowRight"];
        map["ScreenCapture"] = map["FnLockCam"];
        return map;
    }

    public static bool TryGetOffset(string? keyId, out int offset)
    {
        offset = 0;
        if (string.IsNullOrWhiteSpace(keyId)) return false;
        return ById.TryGetValue(keyId.Trim(), out offset);
    }

    public static void SetKey(Span<byte> buffer, int offset, byte r, byte g, byte b)
    {
        if (offset < 0 || offset + 2 >= buffer.Length) return;
        buffer[offset] = r;
        buffer[offset + 1] = g;
        buffer[offset + 2] = b;
        int mirror = offset switch { 349 => 345, 5 => 29, 341 => 317, _ => -1 };
        if (mirror >= 0)
        {
            buffer[mirror] = r;
            buffer[mirror + 1] = g;
            buffer[mirror + 2] = b;
        }
    }
}
