using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

public static class WindowsKeyResolver
{
    public static bool TryResolveLedIndex(
        KeyboardLayout layout,
        ushort makeCode,
        bool extended,
        out int ledIndex,
        bool e1 = false)
    {
        ledIndex = -1;
        string? keyId = ScanCodeMap.ScanCodeToKeyId(makeCode, extended, e1);
        if (keyId == null) return false;
        for (int i = 0; i < layout.Leds.Length; i++)
        {
            var led = layout.Leds[i];
            if (string.Equals(led.Id, keyId, StringComparison.OrdinalIgnoreCase))
            {
                ledIndex = led.Index;
                return true;
            }
        }
        return false;
    }
}
