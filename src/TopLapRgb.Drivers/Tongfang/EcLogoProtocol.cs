using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>机械革命苍龙/耀世（X6 主板）EC Logo 协议（参考 Mechrevo-control-center-linux 内核模块）。</summary>
internal static class EcLogoProtocol
{
    private static readonly (byte Code, int R, int G, int B)[] Palette =
    [
        (1, 255, 255, 255),
        (2, 255, 0, 0),
        (3, 0, 255, 0),
        (4, 0, 0, 255),
        (5, 255, 255, 0),
        (6, 136, 0, 255),
        (7, 0, 255, 255),
    ];

    public const int ProjectIdAddress = 0x740;
    public const byte ProjectId19 = 0x19;
    public const byte ExpectedProjectId = 0x1A;
    public const int RegKeyboardSupport = 0x766;
    public const int RegMode = 0x767;
    public const int RegRed = 0x769;
    public const int RegGreen = 0x76A;
    public const int RegBlue = 0x76B;
    public const int RegApply = 0x78C;
    public const int RegBreathing = 0x7C5; // EC_FAN_RESPECTIVE 低 3 位复用为 Logo 呼吸色码
    public const int RegControl = 0x7AB;
    public const byte ModeMixBit = 0x80;
    public const byte LogoBit = 0x40;
    public const byte BreathingMask = 0x07;
    public const byte ApplicationWhiteKeyboardBit = 0x01;
    public const byte SingleZoneKeyboardBit = 0x04;
    public const byte ApplyBit = 0x10;
    public const byte ControlSupportBit = 0x01;
    public const byte BrightnessMask = 0xE0;
    public const int BrightnessFull = 4;

    public static int ToRaw(byte value) => Math.Min(value * 10 / 51, 50);

    public static byte BrightnessBits(int step) => (byte)((step & 0x07) << 5);

    /// <summary>7 色预置码（白红绿蓝黄紫青 → 1..7）的最近色映射，呼吸色码共用。</summary>
    public static byte NearestPalette(string hex)
    {
        RgbColor color = RgbColor.FromHex(hex);
        byte best = 1;
        int bestDistance = int.MaxValue;
        foreach ((byte code, int r, int g, int b) in Palette)
        {
            int dr = color.R - r;
            int dg = color.G - g;
            int db = color.B - b;
            int distance = dr * dr + dg * dg + db * db;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = code;
            }
        }
        return best;
    }
}
