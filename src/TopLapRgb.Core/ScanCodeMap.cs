namespace TopLapRgb.Core;

/// <summary>PS/2 Set 1 扫描码 → 规范 KeyId（与 layouts/*.json 的 leds[].id 对齐）。</summary>
public static class ScanCodeMap
{
    private static readonly string[] DigitRow = ["D1", "D2", "D3", "D4", "D5", "D6", "D7", "D8", "D9", "D0"];
    private static readonly string[] QRow = ["Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P"];
    private static readonly string[] HomeRow = ["A", "S", "D", "F", "G", "H", "J", "K", "L"];
    private static readonly string[] BottomRow = ["Z", "X", "C", "V", "B", "N", "M"];
    private static readonly string[] FunctionRow = ["F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10"];

    public static string? ScanCodeToKeyId(ushort makeCode, bool extended, bool e1 = false)
    {
        if (e1) return makeCode == 0x45 ? "Pause" : null;
        if (makeCode > 0xFF) return null;
        return extended ? ExtendedKeyId(makeCode) : NormalKeyId(makeCode);
    }

    private static string? NormalKeyId(ushort code)
    {
        if (code is >= 0x02 and <= 0x0B) return DigitRow[code - 0x02];
        if (code is >= 0x10 and <= 0x19) return QRow[code - 0x10];
        if (code is >= 0x1E and <= 0x26) return HomeRow[code - 0x1E];
        if (code is >= 0x2C and <= 0x32) return BottomRow[code - 0x2C];
        if (code is >= 0x3B and <= 0x44) return FunctionRow[code - 0x3B];
        return code switch
        {
            0x01 => "Esc",
            0x0C => "Minus",
            0x0D => "Equal",
            0x0E => "Backspace",
            0x0F => "Tab",
            0x1A => "BracketL",
            0x1B => "BracketR",
            0x1C => "Enter",
            0x1D => "CtrlL",
            0x27 => "Semicolon",
            0x28 => "Quote",
            0x29 => "Tilde",
            0x2A => "ShiftL",
            0x2B => "Backslash",
            0x33 => "Comma",
            0x34 => "Period",
            0x35 => "Slash",
            0x36 => "ShiftR",
            0x37 => "NumMul",
            0x38 => "AltL",
            0x39 => "Space",
            0x3A => "CapsLock",
            0x45 => "NumLock",
            0x46 => "ScrLk",
            0x47 => "Num7",
            0x48 => "Num8",
            0x49 => "Num9",
            0x4A => "NumMinus",
            0x4B => "Num4",
            0x4C => "Num5",
            0x4D => "Num6",
            0x4E => "NumPlus",
            0x4F => "Num1",
            0x50 => "Num2",
            0x51 => "Num3",
            0x52 => "Num0",
            0x53 => "NumDot",
            0x56 => "ISO_Backslash",
            0x57 => "F11",
            0x58 => "F12",
            _ => null,
        };
    }

    private static string? ExtendedKeyId(ushort code) => code switch
    {
        0x1C => "NumEnter",
        0x1D => "CtrlR",
        0x35 => "NumDiv",
        0x37 => "PrtSc",
        0x38 => "AltR",
        0x47 => "Home",
        0x48 => "Up",
        0x49 => "PgUp",
        0x4B => "Left",
        0x4D => "Right",
        0x4F => "End",
        0x50 => "Down",
        0x51 => "PgDn",
        0x52 => "Insert",
        0x53 => "Del",
        0x5B => "WinL",
        0x5C => "WinR",
        0x5D => "Menu",
        _ => null,
    };
}
