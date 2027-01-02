namespace TopLapRgb.Drivers.Aula;

/// <summary>
/// AULA 光子互联（PhotonLink v1.6.1）协议常量与报文编解码。
/// 64 字节载荷以 HID Report ID 0 写入 65 字节报告；单会话固定 pid，请求/响应均带 5 字节头：
/// 请求 [pid,cmd,sub,p3,p4,args...]，响应 [pid,cmd,sub,area/...,status/payload...]。
/// </summary>
internal static class AulaProtocol
{
    public const int PayloadSize = 64;
    public const int ReportSize = 65;
    public const int HeaderSize = 5;
    public const int MaxArgs = PayloadSize - HeaderSize;
    public const int ResponseTimeoutMs = 1000;
    public const int MaxAttempts = 3;

    public const byte ProactivePid = 0xFF;
    public const byte AreaMain = 0;

    public const byte OpRead = 0;
    public const byte OpWrite = 1;

    public const byte CmdSystem = 1;
    public const byte CmdLayout = 3;
    public const byte CmdLightQuery = 5;
    public const byte CmdLightControl = 6;

    public const byte SubSystemInfo = 1;

    public const byte SubLightArea = 1;
    public const byte SubPhysicalLayout = 2;

    public const byte SubGlobal = 1;
    public const byte SubBaseLayer = 2;
    public const byte SubSingleLed = 5;

    public const int SingleLedEntrySize = 6;
    // 载荷字段可容纳多组 6 字节条目，但真机固件每条 SINGLE_LED 只应用第一组，因此驱动逐颗发送。
    public const int MaxSingleLedEntries = 1;

    public const byte StaticMode = 0;
    public const byte FullBrightness = 100;
    // 真机实测 SINGLE_LED 写入纯黑 (0,0,0) 会回落到基础层静态色（当前为橙色），熄灭像素改发 (1,1,1)。
    public const byte OffPwm = 0x01;
    // 设备级亮度校准：AULA 灯珠/白色键帽实际观感比同帧内置键盘偏暗，保持 ToPwm 线性量化后乘固定增益并钳制。
    public const float OutputGain = 2.8f;

    public static byte ApplyOutputGain(byte pwm) =>
        pwm == 0 ? (byte)0 : (byte)Math.Min(255, (int)(pwm * OutputGain + 0.5f));

    /// <summary>按协议约定的响应匹配规则比对报文；主动上报（pid=0xFF）由调用方先过滤。</summary>
    public static bool MatchesResponse(ReadOnlySpan<byte> response, byte pid, byte cmd, byte sub, byte p3, byte p4)
    {
        if (response.Length < PayloadSize) return false;
        if (response[0] != pid || response[1] != cmd || response[2] != sub) return false;
        return cmd switch
        {
            CmdLayout => response[3] == p3 && response[4] == p4,
            CmdLightQuery when sub == SubPhysicalLayout => response[3] == p3 && response[4] == p4,
            CmdLightControl => response[3] == p3,
            _ => true,
        };
    }
}

/// <summary>全局灯光开关（GLOBAL，cmd=6 sub=1）：32 位大端 flags + 16 位大端 sleepTime（分钟）。</summary>
internal readonly record struct AulaGlobalState(uint Flags, ushort SleepTime)
{
    public const uint PowerSwitch1Bit = 0x2u;

    public bool PowerSwitch1 => (Flags & PowerSwitch1Bit) != 0;

    public static AulaGlobalState Parse(ReadOnlySpan<byte> response) => new(
        (uint)(response[5] << 24 | response[6] << 16 | response[7] << 8 | response[8]),
        (ushort)(response[9] << 8 | response[10]));

    /// <summary>保留除 powerSwitch1 外的全部 flags 位与 sleepTime。</summary>
    public void WriteArgs(Span<byte> args, bool powerSwitch1)
    {
        uint flags = (Flags & ~PowerSwitch1Bit) | (powerSwitch1 ? PowerSwitch1Bit : 0u);
        WriteRaw(args, flags);
    }

    /// <summary>按握手回读的原始值原样写回。</summary>
    public void WriteOriginalArgs(Span<byte> args) => WriteRaw(args, Flags);

    private void WriteRaw(Span<byte> args, uint flags)
    {
        args[0] = (byte)(flags >> 24);
        args[1] = (byte)(flags >> 16);
        args[2] = (byte)(flags >> 8);
        args[3] = (byte)flags;
        args[4] = (byte)(SleepTime >> 8);
        args[5] = (byte)SleepTime;
    }
}

/// <summary>基础灯效层（BASE_LAYER，cmd=6 sub=2）：开关、模式、方向、亮度(0..100)、速度(0..100)。</summary>
internal readonly record struct AulaBaseLayerState(byte LightSwitch, byte Mode, byte Direction, byte Brightness, byte Speed)
{
    public static AulaBaseLayerState Parse(ReadOnlySpan<byte> response) =>
        new(response[5], response[6], response[7], response[8], response[9]);

    public void WriteArgs(Span<byte> args)
    {
        args[0] = LightSwitch;
        args[1] = Mode;
        args[2] = Direction;
        args[3] = Brightness;
        args[4] = Speed;
    }
}
