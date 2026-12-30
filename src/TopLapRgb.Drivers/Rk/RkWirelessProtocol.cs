namespace TopLapRgb.Drivers.Rk;

/// <summary>
/// RK 2.4G 无线接收器（VID 3554 PID FA09，0xFF02 接口）的 20 字节定长输入/输出报告协议。
/// 帧结构：13 cmd total index len payload[14] checksum，checksum 为前 19 字节之和。
/// </summary>
internal static class RkWirelessProtocol
{
    public const int PacketSize = 20;
    public const int HeaderSize = 5;
    public const int PayloadPerPacket = 14;
    public const int ChecksumOffset = PacketSize - 1;
    public const byte FrameStart = 0x13;

    public const byte CmdSetGameColors = 0x02;
    public const byte CmdSetLedProfile = 0x04;
    public const byte CmdGetPsd = 0x05;
    public const byte CmdSetLedRgbTab = 0x09;
    public const byte CmdGetLedProfile = 0x44;

    public const int PsdLength = 6;
    public const byte PsdRequestLength = 6;
    public const byte LedProfileRequestLength = 0;

    public static ReadOnlySpan<byte> R98Psd => [0x03, 0x00, 0x00, 0x00, 0x00, 0x53];

    public static byte Checksum(ReadOnlySpan<byte> frame)
    {
        int sum = 0;
        for (int i = 0; i < ChecksumOffset; i++) sum += frame[i];
        return (byte)sum;
    }

    public static void FillRequest(Span<byte> frame, byte command, byte requestLength)
    {
        frame.Clear();
        frame[0] = FrameStart;
        frame[1] = command;
        frame[2] = 1;
        frame[3] = 0;
        frame[4] = requestLength;
        frame[ChecksumOffset] = Checksum(frame);
    }

    public static void FillDataPacket(Span<byte> frame, byte command, byte block, int totalPackets, int packetIndex, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > PayloadPerPacket) throw new ArgumentOutOfRangeException(nameof(payload));
        frame.Clear();
        frame[0] = FrameStart;
        frame[1] = command;
        frame[2] = (byte)totalPackets;
        frame[3] = (byte)packetIndex;
        frame[4] = (byte)((block << 4) | payload.Length);
        payload.CopyTo(frame[HeaderSize..]);
        frame[ChecksumOffset] = Checksum(frame);
    }

    public static bool HasErrorFlag(ReadOnlySpan<byte> frame) =>
        (frame[1] & 0x80) != 0 || (frame[2] & 0x80) != 0;
}
