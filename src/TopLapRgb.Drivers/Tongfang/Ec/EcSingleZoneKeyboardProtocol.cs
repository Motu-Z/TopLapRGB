using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>同方 EC 单区 RGB 键盘协议：0x766 支持位、0x78C 背光、0x767 触发字节、0x769–0x76B RGB、0x7C5 呼吸色码。</summary>
internal static class EcSingleZoneKeyboardProtocol
{
    public const int RegKeyboardSupport = EcLogoProtocol.RegKeyboardSupport;
    public const int RegBacklight = EcLogoProtocol.RegApply;
    public const int RegTrigger = EcLogoProtocol.RegMode;
    public const int RegRed = EcLogoProtocol.RegRed;
    public const int RegGreen = EcLogoProtocol.RegGreen;
    public const int RegBlue = EcLogoProtocol.RegBlue;
    public const int RegBreathing = EcLogoProtocol.RegBreathing;
    public const byte SingleZoneBit = EcLogoProtocol.SingleZoneKeyboardBit;
    public const byte PowerDisableBit = 0x02;
    public const byte BacklightPreserveMask = 0x0D;
    public const byte OffBits = 0x12;
    public const byte TriggerLatchBit = 0x20;
    public const byte TriggerRainbowBit = 0x80;
    public const byte BreathingMask = EcLogoProtocol.BreathingMask;
    public const int BrightnessFull = 4;

    public static byte BrightnessNibble(int level) => level switch
    {
        1 => 0x30,
        2 => 0x50,
        3 => 0x70,
        _ => 0x90,
    };

    public static byte OnBacklight(byte current, int level) =>
        (byte)((current & BacklightPreserveMask) | BrightnessNibble(level));

    public static byte OffBacklight(byte current) =>
        (byte)((current & BacklightPreserveMask) | OffBits);

    public static int DecodeLevel(byte backlight) => (backlight >> 4) switch
    {
        0x02 or 0x03 => 1,
        0x04 or 0x05 => 2,
        0x06 or 0x07 => 3,
        0x08 or 0x09 => 4,
        _ => 0,
    };

    public static int ScaleChannel(int value) =>
        value == 0 ? 0 : Math.Clamp(value * 50 / 255, 1, 50);

    public static (byte R, byte G, byte B) ScaleColor(RgbColor color)
    {
        if (color.R == 255 && color.G == 255 && color.B == 255)
            return (50, 40, 40);
        return ((byte)ScaleChannel(color.R), (byte)ScaleChannel(color.G), (byte)ScaleChannel(color.B));
    }

    public static bool TryReadState(IEcByteReader ec, out EcSingleZoneKeyboardStatus status)
    {
        status = default!;
        if (!ec.TryReadByte(RegBacklight, out byte backlight)
            || !ec.TryReadByte(RegRed, out byte red)
            || !ec.TryReadByte(RegGreen, out byte green)
            || !ec.TryReadByte(RegBlue, out byte blue)
            || !ec.TryReadByte(RegBreathing, out byte breathing))
            return false;
        bool powerDisabled = (backlight & PowerDisableBit) != 0;
        int level = powerDisabled ? 0 : DecodeLevel(backlight);
        int code = breathing & BreathingMask;
        bool on = !powerDisabled && (level > 0 || red != 0 || green != 0 || blue != 0 || code != 0);
        status = new EcSingleZoneKeyboardStatus(on, level, red, green, blue, code, backlight);
        return true;
    }
}

public sealed record EcSingleZoneKeyboardStatus(
    bool On, int Brightness, byte Red, byte Green, byte Blue, int BreathingColor, byte Backlight);
