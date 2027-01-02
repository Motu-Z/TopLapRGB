using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Rk;

/// <summary>R98 协议传输层：有线走 0x208 Feature 报告，无线走 20 字节输入/输出报告。</summary>
internal interface IRkTransport
{
    bool Initialize(Span<byte> profile);
    bool WriteProfile(ReadOnlySpan<byte> profile, int delayMs);
    bool ReadProfile(Span<byte> profile);
    bool SendColors(ReadOnlySpan<byte> payload, int delayMs);
    bool SendColorTable(ReadOnlySpan<byte> payload, int delayMs);
}

internal sealed class RkFeatureTransport : IRkTransport
{
    private static readonly byte[] ReportIdCandidates =
        [0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x10, 0x20, 0xFF];

    private readonly IHidChannel _channel;
    private readonly byte[] _report;
    private readonly int _reportSize;
    private byte? _reportId;
    private long _lastWriteMs;

    public RkFeatureTransport(IHidChannel channel, int featureReportLength)
    {
        _channel = channel;
        _reportSize = Math.Max(featureReportLength, RkProtocol.ReportSize);
        _report = new byte[_reportSize];
    }

    public bool Initialize(Span<byte> profile)
    {
        if (_reportId != null) return true;
        if (!_channel.IsOpen) return false;
        foreach (byte candidate in ReportIdCandidates)
        {
            if (!TryReadLedProfile(candidate, profile)) continue;
            _reportId = candidate;
            return true;
        }
        return false;
    }

    public bool WriteProfile(ReadOnlySpan<byte> profile, int delayMs) =>
        SendCommand(RkProtocol.CmdSetLedProfile, 0, profile, delayMs);

    public bool ReadProfile(Span<byte> profile) =>
        _reportId != null && _channel.IsOpen && TryReadLedProfile(_reportId.Value, profile);

    public bool SendColors(ReadOnlySpan<byte> payload, int delayMs) =>
        SendCommand(RkProtocol.CmdSetGameColors, RkProtocol.GameColorGroup, payload, delayMs);

    public bool SendColorTable(ReadOnlySpan<byte> payload, int delayMs) =>
        SendCommand(RkProtocol.CmdSetLedRgbTab, 0, payload, delayMs);

    private bool TryReadLedProfile(byte reportId, Span<byte> output)
    {
        if (!_channel.IsOpen) return false;
        RkProtocol.FillReport(_report, reportId, RkProtocol.CmdGetLedProfile, 0, 1, 0, ReadOnlySpan<byte>.Empty,
            RkProtocol.LedProfileSize);
        if (!_channel.SetFeature(_report)) return false;
        Thread.Sleep(25);
        if (!_channel.GetFeature(_report)) return false;
        if (_report[1] != RkProtocol.CmdGetLedProfile) return false;
        _report.AsSpan(RkProtocol.HeaderSize, RkProtocol.LedProfileSize).CopyTo(output);
        return true;
    }

    private bool SendCommand(byte command, byte block, ReadOnlySpan<byte> payload, int delayMs)
    {
        if (_reportId == null || !_channel.IsOpen) return false;
        int chunkCapacity = _reportSize - RkProtocol.HeaderSize;
        int packets = payload.Length == 0 ? 1 : (payload.Length + chunkCapacity - 1) / chunkCapacity;
        for (int index = 0; index < packets; index++)
        {
            int offset = index * chunkCapacity;
            int length = Math.Min(chunkCapacity, payload.Length - offset);
            RkProtocol.FillReport(_report, _reportId.Value, command, block, packets, index,
                payload.Slice(offset, length));
            WaitWriteSpacing(delayMs);
            if (!_channel.SetFeature(_report)) return false;
            _lastWriteMs = Environment.TickCount64;
        }
        return true;
    }

    private void WaitWriteSpacing(int delayMs)
    {
        if (delayMs <= 0 || _lastWriteMs <= 0) return;
        long remaining = delayMs - (Environment.TickCount64 - _lastWriteMs);
        if (remaining > 0) Thread.Sleep((int)remaining);
    }
}
