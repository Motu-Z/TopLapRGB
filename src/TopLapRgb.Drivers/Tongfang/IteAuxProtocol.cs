using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

internal enum IteAuxKind
{
    Lightbar,
    Logo,
}

internal readonly record struct IteAuxEffect(byte Code, bool WriteColor, bool Circular, bool SevenColor = false);

/// <summary>同方 ITE 灯带 / USB Logo 的 048D:7001/7000 Feature 报文（9 字节：report id 0 + 8 字节负载）。</summary>
internal static class IteAuxProtocol
{
    public const ushort VendorId = 0x048D;
    public const ushort LightbarPid = 0x7001;
    public const ushort HingePid = 0x7000;
    public const ushort LightbarUsage = 2;
    public const int ReportSize = 9;

    public const byte ControlLightbar = 34;
    public const byte ControlHinge = 33;
    public const byte ControlLogo = 35;
    public const byte BlankLightbar = 2;
    public const byte BlankHinge = 1;
    public const byte BlankLogo = 3;

    public static readonly byte[] SpeedMap = [10, 7, 5, 3, 1];
    public static readonly byte[] BrightnessMap = [0, 25, 50, 75, 100];

    // 厂商七色板（红橙黄绿青蓝紫），灯带七彩呼吸用。
    public static readonly (byte R, byte G, byte B)[] SevenColorPalette =
    [
        (255, 0, 0), (255, 165, 0), (255, 255, 0), (0, 255, 0),
        (0, 255, 255), (0, 0, 255), (139, 0, 255),
    ];

    public static readonly string[] LightbarEffects = ["static", "breathing", "wave", "rain", "color-cycle"];
    public static readonly string[] LetteringLogoEffects = ["static", "breathing", "wave", "rain", "color-cycle"];
    public static readonly string[] IconLogoEffects = ["static", "breathing"];

    private static readonly byte[] CapabilityProbe = [0, 0xA2, 0, 0, 0, 0, 0, 0, 0];

    public static byte Control(IteAuxKind kind) => kind == IteAuxKind.Lightbar ? ControlLightbar : ControlLogo;
    public static byte Blank(IteAuxKind kind) => kind == IteAuxKind.Lightbar ? BlankLightbar : BlankLogo;

    public static bool TryResolve(IteAuxKind kind, bool lettering, string effect, out IteAuxEffect resolved)
    {
        resolved = default;
        string id = Normalize(effect);
        if (kind == IteAuxKind.Lightbar)
        {
            resolved = id switch
            {
                "static" => new IteAuxEffect(1, true, false),
                "breathing" => new IteAuxEffect(2, true, false),
                "wave" => new IteAuxEffect(3, false, true),
                "rain" => new IteAuxEffect(6, true, false),
                "color-cycle" => new IteAuxEffect(2, false, true, SevenColor: true),
                _ => new IteAuxEffect(1, true, false),
            };
            return true;
        }
        if (!lettering)
        {
            resolved = id switch
            {
                "breathing" => new IteAuxEffect(2, true, false),
                _ => new IteAuxEffect(1, true, false),
            };
            return true;
        }
        resolved = id switch
        {
            "static" => new IteAuxEffect(1, true, false),
            "breathing" => new IteAuxEffect(2, true, false),
            "wave" => new IteAuxEffect(3, false, true),
            "rain" => new IteAuxEffect(6, true, false),
            "color-cycle" => new IteAuxEffect(9, false, true),
            _ => new IteAuxEffect(1, true, false),
        };
        return true;
    }

    private static string Normalize(string? effect) => string.IsNullOrWhiteSpace(effect) ? "static" : effect.Trim().ToLowerInvariant();

    /// <summary>返回要发送的报告序列；空表示参数无效。最后一项为效果包（Single 由设备额外重发一次）。</summary>
    public static List<byte[]> BuildApply(IteAuxKind kind, bool lettering, string effect, string colorHex, float brightness, float speed)
    {
        var reports = new List<byte[]>();
        if (brightness <= 0f) return reports;
        TryResolve(kind, lettering, effect, out IteAuxEffect resolved);
        byte control = Control(kind);
        byte blank = Blank(kind);
        int light = Math.Clamp((int)MathF.Round(Math.Clamp(brightness, 0f, 1f) * 4f), 1, 4);
        int speedIndex = Math.Clamp((int)MathF.Round(Math.Clamp(speed, 0f, 1f) * 4f), 0, 4);
        byte speedValue = SpeedMap[speedIndex];
        byte lightValue = BrightnessMap[light];

        if (resolved.SevenColor)
        {
            for (int slot = SevenColorPalette.Length; slot > 0; slot--)
            {
                var c = SevenColorPalette[slot - 1];
                reports.Add([0, 20, blank, (byte)slot, c.R, c.G, c.B, 0, 0]);
            }
        }
        else if (resolved.WriteColor)
        {
            RgbColor color = RgbColor.FromHex(colorHex);
            reports.Add([0, 20, blank, 1, color.R, color.G, color.B, 0, 0]);
        }

        byte b6 = resolved.Circular || resolved.SevenColor ? (byte)8 : (byte)1;
        byte b7 = lettering ? (byte)1 : resolved.Code == 3 ? (byte)1 : (byte)0;
        reports.Add([0, 8, control, resolved.Code, speedValue, lightValue, b6, b7, 0]);
        return reports;
    }

    public static byte[] BuildOff(IteAuxKind kind)
    {
        byte control = Control(kind);
        return [0, 8, control, 255, 1, 50, 0, 0, 0];
    }

    public static byte[] CapabilityReport() => (byte[])CapabilityProbe.Clone();
}
