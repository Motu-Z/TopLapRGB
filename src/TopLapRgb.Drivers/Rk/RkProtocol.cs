using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Rk;

/// <summary>
/// RK G5KB 私有协议（R98 RGB 2.0 / VID 258A PID 0143）：0x208 字节定长 Feature 报告，
/// 首字节为设备描述符上报的 Report ID，后续为命令头 + 分块负载。
/// </summary>
internal static class RkProtocol
{
    public const int ReportSize = 0x208;
    public const int HeaderSize = 8;
    public const int MaxPayloadPerPacket = 0x200;

    public const byte CmdSetLedProfile = 0x04;
    public const byte CmdSetGameColors = 0x06;
    public const byte CmdSetRealData = 0x08;
    public const byte CmdSetLedRgbTab = 0x0A;
    public const byte CmdResetDevice = 0x11;
    public const byte CmdGetLedProfile = 0x84;
    public const byte CmdGetPower = 0x87;
    public const byte CmdGetRealData = 0x88;

    public const int LedProfileSize = 0x80;
    public const int MaxLedSlots = 0x7E;
    public const int GameColorGroup = 0;
    public const int GameColorPayloadSize = MaxLedSlots * 3;
    public const int ColorPlaneRed = 1;
    public const int ColorPlaneGreen = 0;
    public const int ColorPlaneBlue = 2;

    public const int ProfileGaoshouOffset = 9;
    public const int ProfileModeOffset = 10;
    public const int ProfileModeParamOffset = 0x3A;
    public const int ProfileModeParamCount = 24;
    public const int ProfileModeParamStride = 2;
    public const int ModeParamBrightnessMax = 4;
    public const int ModeParamSpeedMax = 3;
    public const int ColorTableModeCount = 24;
    public const int ColorTableHeaderBytes = 0x15;
    public const int ColorTableEntryBytes = 0x15;
    public const int ColorTableColorSlots = 7;
    public const int ColorTableSize = (ColorTableModeCount + 1) * ColorTableEntryBytes;
    public const byte GaoshouEnabled = 1;
    public const byte GaoshouModeCode = 0;
    public const int ProfileSignatureOffset = 0x7E;
    public const byte ProfileSignature0 = 0x5A;
    public const byte ProfileSignature1 = 0xA5;

    public static int ModeBrightnessOffset(int mode) =>
        ProfileModeParamOffset + (mode - 1) * ProfileModeParamStride;

    public static int ModeSpeedOffset(int mode) =>
        ProfileModeParamOffset + (mode - 1) * ProfileModeParamStride + 1;

    public static bool HasValidSignature(ReadOnlySpan<byte> profile)
    {
        if (profile.Length < LedProfileSize) return false;
        byte a = profile[ProfileSignatureOffset];
        byte b = profile[ProfileSignatureOffset + 1];
        return (a == ProfileSignature0 && b == ProfileSignature1)
            || (a == ProfileSignature1 && b == ProfileSignature0);
    }

    public static void FillReport(
        Span<byte> report,
        byte reportId,
        byte command,
        byte block,
        int totalPackets,
        int packetIndex,
        ReadOnlySpan<byte> payload,
        int declaredLength = -1)
    {
        if (report.Length < ReportSize) throw new ArgumentException("Feature 报告缓冲不足 0x208 字节", nameof(report));
        int length = declaredLength >= 0 ? declaredLength : payload.Length;
        report.Clear();
        report[0] = reportId;
        report[1] = command;
        report[2] = block;
        report[3] = 0;
        report[4] = (byte)totalPackets;
        report[5] = (byte)packetIndex;
        report[6] = (byte)(length & 0xFF);
        report[7] = (byte)((length >> 8) & 0xFF);
        payload.CopyTo(report[HeaderSize..]);
    }

    public static void BuildGameColorPayload(ReadOnlySpan<LinearRgba> frame, ReadOnlySpan<int> ledToSlot, Span<byte> payload)
    {
        if (payload.Length < GameColorPayloadSize) throw new ArgumentException("逐键颜色缓冲不足 378 字节", nameof(payload));
        payload[..GameColorPayloadSize].Clear();
        int count = Math.Min(frame.Length, ledToSlot.Length);
        for (int i = 0; i < count; i++)
        {
            int slot = ledToSlot[i];
            if (slot < 0 || slot >= MaxLedSlots) continue;
            RgbColor pwm = frame[i].ToPwm();
            payload[ColorPlaneRed * MaxLedSlots + slot] = pwm.R;
            payload[ColorPlaneGreen * MaxLedSlots + slot] = pwm.G;
            payload[ColorPlaneBlue * MaxLedSlots + slot] = pwm.B;
        }
    }
}
