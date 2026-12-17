using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

public static class WindowsKeyResolver
{
    public static string? VirtualKeyToKeyId(int vk, bool extended)
    {
        if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
        if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
        if (vk >= 0x70 && vk <= 0x7B) return "F" + (vk - 0x6F);
        if (vk >= 0x60 && vk <= 0x69) return "Numpad" + (vk - 0x60);
        return vk switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => extended ? "NumpadEnter" : "Enter",
            0x13 => null,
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
            0x5B or 0x5C => "Windows",
            0x6A => "NumpadMul",
            0x6B => "NumpadPlus",
            0x6D => "NumpadMinus",
            0x6E => "NumpadDecimal",
            0x6F => "NumpadDiv",
            0x90 => "NumLock",
            0xA0 => "ShiftL",
            0xA1 => "ShiftR",
            0xA2 => "CtrlL",
            0xA3 => "CtrlR",
            0xA4 => "AltL",
            0xA5 => "AltGr",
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

    public static bool TryResolveLedIndex(KeyboardLayout layout, int virtualKey, bool extended, out int ledIndex)
    {
        ledIndex = -1;
        string? keyId = VirtualKeyToKeyId(virtualKey, extended);
        if (keyId == null) return false;
        string canonical = CanonicalKeyId(keyId);
        for (int i = 0; i < layout.Leds.Length; i++)
        {
            var led = layout.Leds[i];
            if (string.Equals(CanonicalKeyId(led.Id), canonical, StringComparison.Ordinal)
                || string.Equals(led.Label, keyId, StringComparison.OrdinalIgnoreCase))
            {
                ledIndex = led.Index;
                return true;
            }
        }
        return false;
    }

    private static string CanonicalKeyId(string id)
    {
        if (id.Length == 2 && id[0] == 'D' && char.IsAsciiDigit(id[1])) return id[1].ToString();
        string lower = id.ToLowerInvariant();
        if (lower.Length == 4 && lower.StartsWith("num", StringComparison.Ordinal) && char.IsAsciiDigit(lower[3]))
            return "numpad" + lower[3..];
        return lower switch
        {
            "tilde" => "grave",
            "equal" => "equals",
            "winl" => "windows",
            "altr" => "altgr",
            "copilot" => "copilotkey",
            "up" => "arrowup",
            "down" => "arrowdown",
            "left" => "arrowleft",
            "right" => "arrowright",
            "delete" => "del",
            "numdiv" => "numpaddiv",
            "nummul" => "numpadmul",
            "numminus" => "numpadminus",
            "numplus" => "numpadplus",
            "numdot" => "numpaddecimal",
            "numenter" => "numpadenter",
            _ => lower,
        };
    }
}
