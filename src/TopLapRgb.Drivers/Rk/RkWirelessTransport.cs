using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Rk;

/// <summary>RK 2.4G 无线接收器（3554:FA09）的 20 字节报告传输实现。</summary>
internal sealed class RkWirelessTransport : IRkTransport
{
    private const int MaxAckRetries = 5;
    private const int MaxUnmatchedFrames = 20;
    private const int FrameReadAttemptsPerPacket = 4;

    private readonly IHidChannel _channel;
    private readonly byte[] _frame = new byte[RkWirelessProtocol.PacketSize];
    private readonly byte[] _response = new byte[RkWirelessProtocol.PacketSize];
    private readonly byte[] _psd = new byte[RkWirelessProtocol.PsdLength];
    private bool _psdVerified;

    public RkWirelessTransport(IHidChannel channel) => _channel = channel;

    public bool TryIdentify()
    {
        if (_psdVerified) return true;
        if (!ReadBlock(RkWirelessProtocol.CmdGetPsd, RkWirelessProtocol.PsdRequestLength, _psd)) return false;
        _psdVerified = _psd.AsSpan().SequenceEqual(RkWirelessProtocol.R98Psd);
        return _psdVerified;
    }

    public bool Initialize(Span<byte> profile)
    {
        if (!TryIdentify()) return false;
        return ReadBlock(RkWirelessProtocol.CmdGetLedProfile, RkWirelessProtocol.LedProfileRequestLength, profile);
    }

    public bool WriteProfile(ReadOnlySpan<byte> profile, int delayMs) =>
        WriteBlock(RkWirelessProtocol.CmdSetLedProfile, 0, profile, delayMs);

    public bool SendColors(ReadOnlySpan<byte> payload, int delayMs) =>
        WriteBlock(RkWirelessProtocol.CmdSetGameColors, RkProtocol.GameColorGroup, payload, delayMs);

    public bool SendColorTable(ReadOnlySpan<byte> payload, int delayMs) =>
        WriteBlock(RkWirelessProtocol.CmdSetLedRgbTab, 0, payload, delayMs);

    private bool ReadBlock(byte command, byte requestLength, Span<byte> output)
    {
        if (!_channel.IsOpen || output.Length == 0) return false;
        int expectedPackets = (output.Length + RkWirelessProtocol.PayloadPerPacket - 1) / RkWirelessProtocol.PayloadPerPacket;
        RkWirelessProtocol.FillRequest(_frame, command, requestLength);
        if (!_channel.Write(_frame)) return false;

        var seen = new bool[expectedPackets];
        int received = 0;
        int attempts = expectedPackets * FrameReadAttemptsPerPacket + 8;
        for (int i = 0; i < attempts && received < expectedPackets; i++)
        {
            if (!_channel.Read(_response)) continue;
            if (_response[0] != RkWirelessProtocol.FrameStart) continue;
            if ((_response[1] & 0x7f) != command) continue;
            if (RkWirelessProtocol.HasErrorFlag(_response)) return false;
            int total = _response[2] & 0x7f;
            int index = _response[3];
            if (total != expectedPackets || index >= expectedPackets || seen[index]) continue;
            seen[index] = true;
            received++;
            int offset = index * RkWirelessProtocol.PayloadPerPacket;
            int length = Math.Min(_response[4] & 0x0f, RkWirelessProtocol.PayloadPerPacket);
            int available = Math.Min(length, output.Length - offset);
            if (available > 0) _response.AsSpan(RkWirelessProtocol.HeaderSize, available).CopyTo(output[offset..]);
        }
        return received == expectedPackets;
    }

    /// <summary>
    /// 逐包写入并等待同命令、同序号 ACK。2.4G 接收器对多包流水线会触发 RF 重传风暴（实测多包连发反而到秒级），
    /// 逐包流控时每包约 10 ms，27 包整帧约 0.3 s；盲等官方 15 ms / 旧实现 25 ms 是此前的帧率瓶颈。
    /// </summary>
    private bool WriteBlock(byte command, byte block, ReadOnlySpan<byte> payload, int delayMs)
    {
        if (!_channel.IsOpen) return false;
        int totalPackets = payload.Length == 0
            ? 1
            : (payload.Length + RkWirelessProtocol.PayloadPerPacket - 1) / RkWirelessProtocol.PayloadPerPacket;
        for (int index = 0; index < totalPackets; index++)
        {
            int offset = index * RkWirelessProtocol.PayloadPerPacket;
            int length = Math.Min(RkWirelessProtocol.PayloadPerPacket, Math.Max(0, payload.Length - offset));
            ReadOnlySpan<byte> chunk = length > 0 ? payload.Slice(offset, length) : ReadOnlySpan<byte>.Empty;
            if ((command & 0x80) != 0 || command == 6)
            {
                RkWirelessProtocol.FillDataPacket(_frame, command, block, totalPackets, index, chunk);
                if (!_channel.Write(_frame)) return false;
                continue;
            }
            int retries = 0;
            while (true)
            {
                RkWirelessProtocol.FillDataPacket(_frame, command, block, totalPackets, index, chunk);
                if (!_channel.Write(_frame)) return false;
                AckResult ack = WaitAck(command, index);
                if (ack == AckResult.Ok) break;
                if (ack != AckResult.Timeout || retries >= MaxAckRetries) return false;
                retries++;
                if (delayMs > 0) Thread.Sleep(delayMs);
            }
        }
        return true;
    }

    /// <summary>等待命令与序号都匹配的回包；错误标志按可重试处理，直到收到正确 ACK 或读超时。</summary>
    private AckResult WaitAck(byte command, int expectedIndex)
    {
        for (int i = 0; i < MaxUnmatchedFrames; i++)
        {
            if (!_channel.Read(_response)) return AckResult.Timeout;
            if (_response[0] != RkWirelessProtocol.FrameStart) continue;
            if ((_response[1] & 0x7f) != command) continue;
            int index = _response[3];
            if (index != expectedIndex) continue;
            if (RkWirelessProtocol.HasErrorFlag(_response)) return AckResult.Rejected;
            return AckResult.Ok;
        }
        return AckResult.Timeout;
    }

    private enum AckResult { Ok, Timeout, Rejected }
}
