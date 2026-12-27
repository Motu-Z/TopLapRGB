namespace TopLapRgb.Drivers.Tongfang;

/// <summary>同方 EC 直控灯带协议（无 USB 7001 时回退）：AC/DC 两组控制与 RGB 寄存器。</summary>
internal static class EcLightbarProtocol
{
    public const int SupportAcAddress = 1893;
    public const int SupportDcAddress = 1934;
    public const byte SupportAcBit = 0x40;
    public const byte SupportDcBit = 0x10;

    public const int AcControl = 1864;
    public const int AcRed = 1865;
    public const int AcGreen = 1866;
    public const int AcBlue = 1867;
    public const int DcControl = 2018;
    public const int DcRed = 2019;
    public const int DcGreen = 2020;
    public const int DcBlue = 2021;

    public const byte PowerMask = 0xFA;
    public const byte PowerOnBits = 0x01;
    public const byte PowerOffBits = 0x05;
    public const byte EffectMask = 0x72;
    public const byte EffectStatic = 0x01;
    public const byte EffectBreathing = 0x09;
    public const byte EffectColorCycle = 0x89;
    public const int BrightnessFull = 4;

    public static bool IsSupported(byte acSupport, byte dcSupport) =>
        (acSupport & SupportAcBit) != 0 || (dcSupport & SupportDcBit) != 0;

    public static bool IsOn(byte control) => (control & 0x04) == 0 && (control & 0x01) != 0;

    public static byte PowerControl(byte old, bool on) =>
        (byte)((old & PowerMask) | (on ? PowerOnBits : PowerOffBits));

    public static byte EffectControl(byte old, string? effect) =>
        (byte)((old & EffectMask) | EffectBits(effect));

    public static byte EffectBits(string? effect) =>
        (effect ?? "").Trim().ToLowerInvariant() switch
        {
            "breathing" => EffectBreathing,
            "color-cycle" => EffectColorCycle,
            _ => EffectStatic,
        };

    public static int ScaleChannel(byte value, int brightnessStep) =>
        Math.Clamp((int)Math.Round(value * 100 / 255.0 * 2 * (brightnessStep / (double)BrightnessFull)), 0, 255);
}
