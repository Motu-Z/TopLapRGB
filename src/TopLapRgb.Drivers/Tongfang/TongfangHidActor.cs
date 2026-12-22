using System.Threading.Channels;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>单线程 HID 串行 Actor：所有 Feature/Output 读写与整帧提交在独占线程内完成。</summary>
internal sealed class TongfangHidActor : IDisposable
{
    private const int QueueCapacity = 32;

    private enum ActorOp : byte
    {
        SetFeature,
        GetFeature,
        WriteAll,
        WriteFrame,
        Open,
        Close,
        Stop,
    }

    private struct ActorCommand
    {
        public ActorOp Op;
        public object? Data;
        public bool Force;
    }

    private readonly IHidChannel _channel;
    private readonly int _featureReportLength;
    private readonly int _outputReportLength;
    private readonly byte[] _readRequest;
    private readonly byte[] _frameFeature;
    private readonly byte[] _frameCommitFeature;
    private readonly byte[] _report;
    private readonly byte[] _lastFrame = new byte[TongfangIds.FrameSize];
    private readonly Channel<ActorCommand> _commands;
    private readonly ChannelWriter<ActorCommand> _writer;
    private readonly ChannelReader<ActorCommand> _reader;
    private readonly SemaphoreSlim _signal = new(0);
    private readonly ManualResetEventSlim _done = new(false, 32);
    private readonly object _submitLock = new();
    private readonly Thread _thread;
    private bool _hasLastFrame;
    private bool _lastOk;
    private bool _lastSkipped;
    private int _lastApplied;
    private bool _disposed;

    public TongfangHidActor(IHidChannel channel, int featureReportLength, int outputReportLength)
    {
        _channel = channel;
        _featureReportLength = featureReportLength;
        _outputReportLength = outputReportLength;
        _readRequest = FirmwareCodec.ReadLightingRequest(featureReportLength);
        _frameFeature = FirmwareCodec.FrameFeature(featureReportLength);
        _frameCommitFeature = FirmwareCodec.EffectFrame(FirmwareCodec.CustomFrameCode, 100, 0, 0, false, featureReportLength);
        _report = new byte[outputReportLength];
        _commands = Channel.CreateBounded<ActorCommand>(new BoundedChannelOptions(QueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _writer = _commands.Writer;
        _reader = _commands.Reader;
        _thread = new Thread(Run) { IsBackground = true, Name = "TopLapRgb.TongfangHid" };
        _thread.Start();
    }

    public bool IsOpen => _channel.IsOpen;

    public bool SetFeature(byte[] request) => Submit(new ActorCommand { Op = ActorOp.SetFeature, Data = request });

    public bool GetFeature(byte[] response) => Submit(new ActorCommand { Op = ActorOp.GetFeature, Data = response });

    public bool WriteAll(List<HidWrite> writes, out int applied)
    {
        bool ok = Submit(new ActorCommand { Op = ActorOp.WriteAll, Data = writes });
        applied = _lastApplied;
        return ok;
    }

    public bool WriteFrame(byte[] frame512, bool forceFull, out bool skipped)
    {
        bool ok = Submit(new ActorCommand { Op = ActorOp.WriteFrame, Data = frame512, Force = forceFull });
        skipped = _lastSkipped;
        return ok;
    }

    public bool Open() => Submit(new ActorCommand { Op = ActorOp.Open });

    public void CloseHandle() => Submit(new ActorCommand { Op = ActorOp.Close });

    private bool Submit(in ActorCommand command)
    {
        lock (_submitLock)
        {
            if (_disposed) return false;
            _done.Reset();
            if (!_writer.TryWrite(command)) return false;
            _signal.Release();
            _done.Wait();
            return _lastOk;
        }
    }

    private void Run()
    {
        while (true)
        {
            _signal.Wait();
            while (_reader.TryRead(out var command))
            {
                if (command.Op == ActorOp.Stop)
                {
                    _channel.Dispose();
                    _lastOk = true;
                    _done.Set();
                    return;
                }
                try
                {
                    Execute(in command);
                }
                catch
                {
                    _lastOk = false;
                }
                finally
                {
                    _done.Set();
                }
            }
        }
    }

    private void Execute(in ActorCommand command)
    {
        switch (command.Op)
        {
            case ActorOp.SetFeature:
                _lastOk = SetFeatureCore((byte[])command.Data!);
                break;
            case ActorOp.GetFeature:
                _lastOk = GetFeatureCore((byte[])command.Data!);
                break;
            case ActorOp.WriteAll:
                _lastOk = WriteAllCore((List<HidWrite>)command.Data!, out _lastApplied);
                break;
            case ActorOp.WriteFrame:
                _lastOk = WriteFrameCore((byte[])command.Data!, command.Force, out _lastSkipped);
                break;
            case ActorOp.Open:
                _lastOk = OpenCore();
                break;
            case ActorOp.Close:
                _hasLastFrame = false;
                _channel.Dispose();
                _lastOk = true;
                break;
        }
    }

    private bool CanWrite() => _channel.IsOpen && _channel is not IHidChannelHealth { IsAbandoned: true };

    private bool OpenCore()
    {
        if (_channel is IHidChannelHealth { IsAbandoned: true }) return false;
        if (!_channel.Open()) return false;
        _hasLastFrame = false;
        return true;
    }

    private bool SetFeatureCore(byte[] request)
    {
        if (!CanWrite()) return false;
        return _channel.SetFeature(request);
    }

    private bool GetFeatureCore(byte[] response)
    {
        if (!CanWrite()) return false;
        return _channel.GetFeature(response);
    }

    private bool WriteAllCore(List<HidWrite> writes, out int applied)
    {
        applied = 0;
        foreach (var item in writes)
        {
            if (!CanWrite()) return false;
            bool ok = item.Output ? _channel.Write(item.Data) : _channel.SetFeature(item.Data);
            if (!ok) return false;
            applied++;
        }
        return true;
    }

    private bool WriteFrameCore(byte[] frame512, bool forceFull, out bool skipped)
    {
        skipped = false;
        if (frame512.Length != TongfangIds.FrameSize || !CanWrite()) return false;
        // 6×21 整帧（512 B 硬件帧）去重：完全一致且非强制时跳过全部 HID 写入。
        if (!forceFull && _hasLastFrame && frame512.AsSpan().SequenceEqual(_lastFrame))
        {
            skipped = true;
            return true;
        }
        if (!_channel.SetFeature(_frameFeature))
        {
            _hasLastFrame = false;
            return false;
        }
        int chunkCount = TongfangFrameTransmit.GetChunkCount(_outputReportLength);
        for (int i = 0; i < chunkCount; i++)
        {
            TongfangFrameTransmit.SplitChunk(frame512, i, _report, _outputReportLength);
            if (!_channel.Write(_report))
            {
                _hasLastFrame = false;
                return false;
            }
        }
        if (!_channel.SetFeature(_frameCommitFeature))
        {
            _hasLastFrame = false;
            return false;
        }
        frame512.AsSpan().CopyTo(_lastFrame);
        _hasLastFrame = true;
        return true;
    }

    public void Dispose()
    {
        bool joined = false;
        lock (_submitLock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_writer.TryWrite(new ActorCommand { Op = ActorOp.Stop }))
            {
                _signal.Release();
                joined = _thread.Join(2000);
            }
        }
        _commands.Writer.TryComplete();
        if (!joined) return;
        _signal.Dispose();
        _done.Dispose();
    }
}
