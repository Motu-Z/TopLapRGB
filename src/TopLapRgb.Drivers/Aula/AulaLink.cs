using System.Numerics;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Aula;

/// <summary>握手（只读）回读到的设备能力与原始灯光状态；进入推流前用于建立映射，脱离时据此恢复。</summary>
internal sealed class AulaHandshake
{
    public AulaHandshake(int rows, int columns, byte[] matrix, int totalLeds, int baseEffectCount,
        AulaGlobalState global, AulaBaseLayerState baseLayer)
    {
        Rows = rows;
        Columns = columns;
        Matrix = matrix;
        TotalLeds = totalLeds;
        BaseEffectCount = baseEffectCount;
        Global = global;
        BaseLayer = baseLayer;
    }

    public int Rows { get; }
    public int Columns { get; }
    /// <summary>按行优先存放的物理布局方向位掩码（rows×columns）。</summary>
    public byte[] Matrix { get; }
    public int TotalLeds { get; }
    public int BaseEffectCount { get; }
    public AulaGlobalState Global { get; }
    public AulaBaseLayerState BaseLayer { get; }

    public byte MaskAt(int row, int column) => Matrix[row * Columns + column];
}

/// <summary>PhotonLink 请求/响应通道：固定会话 pid，写 65 字节报告并等待匹配的 64 字节载荷响应，超时重试 3 次。</summary>
internal sealed class AulaLink : IDisposable
{
    private const int MaxAreaCount = (AulaProtocol.PayloadSize - 4) / 6;
    private const int MaxRows = 16;
    private const int MaxColumns = AulaProtocol.MaxArgs;
    // Win32 ERROR_TIMEOUT：平台通道单次读取有界等待超时，不代表设备离线。
    private const int TransportTimeoutError = 1460;

    private readonly IHidChannel _channel;
    private readonly int _responseTimeoutMs;
    private readonly byte[] _report = new byte[AulaProtocol.ReportSize];
    private readonly byte[] _raw = new byte[AulaProtocol.ReportSize];
    private readonly byte[] _payload = new byte[AulaProtocol.PayloadSize];
    private readonly byte[] _scratch = new byte[AulaProtocol.PayloadSize];
    private bool _disposed;

    public AulaLink(IHidChannel channel, byte? pid = null)
        : this(channel, pid, AulaProtocol.ResponseTimeoutMs)
    {
    }

    internal AulaLink(IHidChannel channel, byte? pid, int responseTimeoutMs)
    {
        _channel = channel;
        Pid = pid ?? (byte)Random.Shared.Next(1, 255);
        _responseTimeoutMs = responseTimeoutMs > 0 ? responseTimeoutMs : AulaProtocol.ResponseTimeoutMs;
    }

    public byte Pid { get; }

    /// <summary>发送一次请求并把匹配响应的 64 字节载荷拷入 response；超时按协议约定最多重试 3 次。</summary>
    public bool Request(byte cmd, byte sub, byte p3, byte p4, ReadOnlySpan<byte> args, Span<byte> response)
    {
        if (_disposed || args.Length > AulaProtocol.MaxArgs || response.Length < AulaProtocol.PayloadSize) return false;
        if (!_channel.IsOpen) return false;
        if (_channel is IHidChannelHealth { IsAbandoned: true }) return false;
        for (int attempt = 0; attempt < AulaProtocol.MaxAttempts; attempt++)
        {
            _report.AsSpan().Clear();
            Span<byte> payload = _report.AsSpan(1, AulaProtocol.PayloadSize);
            payload[0] = Pid;
            payload[1] = cmd;
            payload[2] = sub;
            payload[3] = p3;
            payload[4] = p4;
            args.CopyTo(payload[AulaProtocol.HeaderSize..]);
            if (!_channel.Write(_report)) return false;
            if (TryAwaitResponse(cmd, sub, p3, p4, response)) return true;
        }
        return false;
    }

    /// <summary>发出无需解析响应的控制命令。</summary>
    public bool Command(byte cmd, byte sub, byte p3, byte p4, ReadOnlySpan<byte> args) =>
        Request(cmd, sub, p3, p4, args, _scratch);

    private bool TryAwaitResponse(byte cmd, byte sub, byte p3, byte p4, Span<byte> response)
    {
        long deadline = Environment.TickCount64 + _responseTimeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (_channel is IHidChannelHealth { IsAbandoned: true }) return false;
            _raw.AsSpan().Clear();
            if (_channel.Read(_raw))
            {
                // 65 字节输入报告首字节为 Report ID 0，后 64 字节为报文载荷。
                _raw.AsSpan(1, AulaProtocol.PayloadSize).CopyTo(_payload);
                if (_payload[0] == AulaProtocol.ProactivePid) continue;
                if (!AulaProtocol.MatchesResponse(_payload, Pid, cmd, sub, p3, p4)) continue;
                _payload.AsSpan().CopyTo(response);
                return true;
            }
            if (_channel is IHidChannelHealth { IsAbandoned: true }) return false;
            // 平台通道每次读取最多等待 150ms，超时后在响应截止前继续轮询。
            if (_channel.LastError == TransportTimeoutError) continue;
            return false;
        }
        return false;
    }

    /// <summary>仅发送 READ 请求完成握手：系统信息、灯区、逐行物理布局、原始 GLOBAL/BASE_LAYER。全程不写灯光状态。</summary>
    public bool TryHandshake(out AulaHandshake handshake, out string error)
    {
        handshake = null!;
        error = "";
        Span<byte> response = stackalloc byte[AulaProtocol.PayloadSize];

        // system.getDeviceInfo [pid,1,1]：e=r[3..]，e[40]=runMode，e[46]=rowNum，e[47]=colNum
        if (!Request(AulaProtocol.CmdSystem, AulaProtocol.SubSystemInfo, 0, 0, ReadOnlySpan<byte>.Empty, response))
        {
            error = "读取系统信息失败";
            return false;
        }
        if (response[43] == 0)
        {
            error = "设备处于 Boot 模式";
            return false;
        }
        int infoRows = response[49];
        int infoCols = response[50];

        // getLightArea [pid,5,1]：r[3]=灯区数，第 i 区从 r[4+6i] 起 [areaID,powerCount,row,col,baseEffectCount,effectLayerCount]
        if (!Request(AulaProtocol.CmdLightQuery, AulaProtocol.SubLightArea, 0, 0, ReadOnlySpan<byte>.Empty, response))
        {
            error = "读取灯区信息失败";
            return false;
        }
        int areaCount = response[3];
        if (areaCount < 1 || areaCount > MaxAreaCount)
        {
            error = $"灯区数量异常({areaCount})";
            return false;
        }
        int areaRows = 0, areaCols = 0, baseEffectCount = 0;
        bool foundArea = false;
        for (int i = 0; i < areaCount; i++)
        {
            int offset = 4 + i * 6;
            if (response[offset] != AulaProtocol.AreaMain) continue;
            areaRows = response[offset + 2];
            areaCols = response[offset + 3];
            baseEffectCount = response[offset + 4];
            foundArea = true;
            break;
        }
        if (!foundArea)
        {
            error = "未找到主灯区";
            return false;
        }
        int rows = areaRows != 0 ? areaRows : infoRows != 0 ? infoRows : 5;
        int cols = areaCols != 0 ? areaCols : infoCols != 0 ? infoCols : 14;
        if (rows < 1 || rows > MaxRows || cols < 1 || cols > MaxColumns)
        {
            error = $"布局尺寸异常({rows}x{cols})";
            return false;
        }

        // getPhysicalLayout [pid,5,2,area,row]：响应 [pid,5,2,area,row,mask...]
        var matrix = new byte[rows * cols];
        int totalLeds = 0;
        for (int row = 0; row < rows; row++)
        {
            if (!Request(AulaProtocol.CmdLightQuery, AulaProtocol.SubPhysicalLayout, AulaProtocol.AreaMain, (byte)row,
                    ReadOnlySpan<byte>.Empty, response))
            {
                error = $"读取物理布局第 {row} 行失败";
                return false;
            }
            if (response[3] != AulaProtocol.AreaMain || response[4] != row)
            {
                error = $"物理布局第 {row} 行响应不匹配";
                return false;
            }
            for (int col = 0; col < cols; col++)
            {
                byte mask = response[5 + col];
                matrix[row * cols + col] = mask;
                totalLeds += BitOperations.PopCount(mask);
            }
        }
        if (totalLeds == 0)
        {
            error = "物理布局没有可用 LED";
            return false;
        }

        // getGlobalControl [pid,6,1,area,0]
        if (!Request(AulaProtocol.CmdLightControl, AulaProtocol.SubGlobal, AulaProtocol.AreaMain, AulaProtocol.OpRead,
                ReadOnlySpan<byte>.Empty, response))
        {
            error = "读取全局灯光开关失败";
            return false;
        }
        if (response[3] != AulaProtocol.AreaMain)
        {
            error = "全局灯光开关响应灯区不匹配";
            return false;
        }
        AulaGlobalState global = AulaGlobalState.Parse(response);

        // getBaseLayerControl [pid,6,2,area,0]
        if (!Request(AulaProtocol.CmdLightControl, AulaProtocol.SubBaseLayer, AulaProtocol.AreaMain, AulaProtocol.OpRead,
                ReadOnlySpan<byte>.Empty, response))
        {
            error = "读取基础灯光层失败";
            return false;
        }
        if (response[3] != AulaProtocol.AreaMain)
        {
            error = "基础灯光层响应灯区不匹配";
            return false;
        }
        AulaBaseLayerState baseLayer = AulaBaseLayerState.Parse(response);

        handshake = new AulaHandshake(rows, cols, matrix, totalLeds, baseEffectCount, global, baseLayer);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _channel.Dispose(); } catch { }
    }
}
