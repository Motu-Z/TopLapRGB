using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Langtu;

/// <summary>狼途 T98 RGB 键盘：自定义模式每帧 6 块 54 字节 RGB 写入；协议只写不答。</summary>
public sealed class LangtuLightingDevice : ILightingDevice, IRawSlotTestable
{
    public const string Id = "langtu-t98";
    private const int SwitchDelayMs = 10;
    private const int ReloadDelayMs = 100;

    private static readonly byte[] EnterCustomPayload = [LangtuProtocol.CustomEffectMode - 1, 0, 0, 0, 0];
    private static readonly byte[] ConfirmCustomPayload = [0, 0];
    private static readonly byte[] BeginCustomPayload = [1];
    private static readonly IReadOnlySet<int> NoMirrorOffsets = new HashSet<int>();

    private readonly IHidChannel _channel;
    private readonly KeyboardLayout _layout;
    private readonly int[] _ledToKeyIndex;
    private readonly byte[] _report;
    private readonly object _gate = new();
    private IReadOnlyDictionary<string, int> _keyOverrides;
    private bool _streaming;
    private bool _customMode;
    private bool _faulted;
    private bool _disposed;

    internal LangtuLightingDevice(DeviceKey key, IHidChannel channel, KeyboardLayout layout, int outputReportLength, string? deviceName = null, KeyOverrideStore? overrideStore = null)
    {
        Key = key;
        _channel = channel;
        _layout = layout;
        _keyOverrides = LangtuKeyMap.SanitizeOverrides((overrideStore ?? KeyOverrideStore.Default).Load(key));
        _ledToKeyIndex = LangtuKeyMap.ForLayout(layout, _keyOverrides);
        _report = new byte[Math.Max(outputReportLength, LangtuProtocol.ReportSize)];
        Capabilities = new DeviceCapabilities(
            HwCapability.PerKey,
            0,
            DeviceFormFactor.Keyboard,
            IsBuiltIn: false,
            SupportsCalibration: true,
            SupportsFirmwareRead: false,
            SupportsFirmwarePersist: false,
            SupportsIdleControl: false,
            SupportsLayers: true,
            SupportsMask: true,
            DefaultName: string.IsNullOrWhiteSpace(deviceName) ? "LANGTU Keyboard" : deviceName.Trim());
    }

    public DeviceKey Key { get; }
    public string DriverId => Id;
    public DeviceCapabilities Capabilities { get; }
    public IFirmwareController? Firmware => null;

    public bool SoftwareStreaming
    {
        get
        {
            lock (_gate) return _streaming;
        }
    }

    public bool Faulted
    {
        get
        {
            lock (_gate) return _faulted;
        }
    }

    public bool BeginSoftwareStreaming()
    {
        lock (_gate)
        {
            if (_disposed || _faulted) return false;
            if (!EnsureCustomModeLocked()) return false;
            _streaming = true;
            return true;
        }
    }

    public bool ReenterSoftwareStreaming() => BeginSoftwareStreaming();

    public void StopSoftwareStreaming()
    {
        lock (_gate) _streaming = false;
    }

    public bool HandBackToFirmware()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _streaming = false;
            _customMode = false;
            if (!SendLocked(LangtuProtocol.CmdReloadLight, ReadOnlySpan<byte>.Empty)) return false;
            Thread.Sleep(ReloadDelayMs);
            return true;
        }
    }

    public bool HandBackBestEffort()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _streaming = false;
            _customMode = false;
            return WriteLocked(LangtuProtocol.CmdReloadLight, ReadOnlySpan<byte>.Empty);
        }
    }

    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame)
    {
        lock (_gate)
        {
            if (_disposed || _faulted) return false;
            if (!_streaming || !_customMode) return false;
            Span<byte> table = stackalloc byte[LangtuProtocol.BlockCount * LangtuProtocol.KeysPerBlock * 3];
            table.Clear();
            int count = Math.Min(frame.Length, _ledToKeyIndex.Length);
            for (int i = 0; i < count; i++)
            {
                int keyIndex = _ledToKeyIndex[i];
                if (keyIndex < 0) continue;
                RgbColor pwm = frame[i].ToPwm();
                int offset = keyIndex * 3;
                table[offset] = pwm.R;
                table[offset + 1] = pwm.G;
                table[offset + 2] = pwm.B;
            }
            if (!SendTableLocked(table)) return false;
            return true;
        }
    }

    public int RawFrameSize => LangtuProtocol.KeySlotCount * LangtuKeyMap.SlotStride;
    public int RawSlotStride => LangtuKeyMap.SlotStride;
    public int RawFirstSlotOffset => 0;

    public bool TryWriteRawSlotFrame(ReadOnlySpan<byte> rawFrame)
    {
        if (rawFrame.Length != RawFrameSize) return false;
        Span<byte> table = stackalloc byte[LangtuProtocol.BlockCount * LangtuProtocol.KeysPerBlock * 3];
        table.Clear();
        rawFrame.CopyTo(table);
        lock (_gate)
        {
            if (_disposed || _faulted) return false;
            if (!EnsureCustomModeLocked()) return false;
            return SendTableLocked(table);
        }
    }

    public IReadOnlyDictionary<string, int> GetReferenceKeyMap() => LangtuKeyMap.BuildReferenceSlotMap();

    public IReadOnlySet<int> GetReferenceMirrorOffsets() => NoMirrorOffsets;

    public IReadOnlyDictionary<string, int> GetKeyMapForLayout(KeyboardLayout layout)
    {
        IReadOnlyDictionary<string, int> overrides;
        lock (_gate) overrides = new Dictionary<string, int>(_keyOverrides, StringComparer.OrdinalIgnoreCase);
        return LangtuKeyMap.BuildKeyMap(layout, overrides);
    }

    public void ApplyKeyOverrides(IReadOnlyDictionary<string, int> overrides)
    {
        lock (_gate)
        {
            _keyOverrides = LangtuKeyMap.SanitizeOverrides(overrides);
            var map = LangtuKeyMap.ForLayout(_layout, _keyOverrides);
            Array.Copy(map, _ledToKeyIndex, _ledToKeyIndex.Length);
        }
    }

    public bool SaveStaticFrame(ReadOnlySpan<LinearRgba> frame, bool persist) => false;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _streaming = false;
            try { _channel.Dispose(); } catch { }
        }
    }

    private bool EnsureCustomModeLocked()
    {
        if (_customMode) return true;
        if (!SendLocked(LangtuProtocol.CmdSetEffect, EnterCustomPayload)) return false;
        Thread.Sleep(SwitchDelayMs);
        if (!SendLocked(LangtuProtocol.CmdConfirmCustom, ConfirmCustomPayload)) return false;
        Thread.Sleep(SwitchDelayMs);
        _customMode = true;
        return true;
    }

    private bool SendTableLocked(ReadOnlySpan<byte> table)
    {
        if (!SendLocked(LangtuProtocol.CmdBeginCustomRgb, BeginCustomPayload)) return false;
        int blockBytes = LangtuProtocol.KeysPerBlock * 3;
        for (int block = 0; block < LangtuProtocol.BlockCount; block++)
        {
            if (!SendLocked((byte)(LangtuProtocol.FirstBlockCommand + block), table.Slice(block * blockBytes, blockBytes)))
                return false;
        }
        return true;
    }

    private bool SendLocked(byte command, ReadOnlySpan<byte> payload)
    {
        if (!WriteLocked(command, payload))
        {
            _faulted = true;
            _streaming = false;
            return false;
        }
        return true;
    }

    private bool WriteLocked(byte command, ReadOnlySpan<byte> payload)
    {
        if (_disposed) return false;
        if (!_channel.IsOpen) return false;
        LangtuProtocol.WriteReport(_report, command, payload);
        return _channel.Write(_report);
    }
}
