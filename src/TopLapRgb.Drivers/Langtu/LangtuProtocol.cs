namespace TopLapRgb.Drivers.Langtu;

/// <summary>T98 私有协议：64 字节定长帧，无 Report ID；写 HID 需前置报告号 0x00。</summary>
internal static class LangtuProtocol
{
    public const int FrameSize = 64;
    public const int ReportSize = 65;
    public const int MaxPayload = 59;
    private const int ReportCommandOffset = 5;
    private const int ReportPayloadOffset = 6;

    public const byte CmdSetEffect = 0x07;
    public const byte CmdReloadLight = 0x08;
    public const byte CmdBeginCustomRgb = 0x09;
    public const byte CmdConfirmCustom = 0x0B;
    public const byte FirstBlockCommand = 0xF0;
    public const int KeysPerBlock = 18;
    public const int BlockCount = 6;
    public const int KeySlotCount = 104;
    public const byte CustomEffectMode = 24;

    public static void WriteReport(Span<byte> report, byte command, ReadOnlySpan<byte> payload)
    {
        if (report.Length < ReportSize) throw new ArgumentException("报告缓冲不足 65 字节", nameof(report));
        if (payload.Length > MaxPayload) throw new ArgumentException("负载超过 59 字节", nameof(payload));
        report.Clear();
        report[1] = 0xAA;
        report[2] = 0x55;
        report[3] = 0xCC;
        report[4] = 0x33;
        report[ReportCommandOffset] = command;
        payload.CopyTo(report[ReportPayloadOffset..]);
    }
}
