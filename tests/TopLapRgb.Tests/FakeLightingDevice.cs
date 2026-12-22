using TopLapRgb.Core;

namespace TopLapRgb.Tests;

internal sealed class FakeLightingDevice : ILightingDevice
{
    private readonly object _gate = new();
    private bool _streaming;
    private bool _faulted;
    private bool _disposed;
    private int _beginCalls;
    private int _reenterCalls;
    private int _stopCalls;
    private int _handBackCalls;
    private int _submitCalls;
    private int _saveCalls;
    private int _disposeCalls;

    public FakeLightingDevice(IFirmwareController? firmware = null)
    {
        Firmware = firmware;
        Key = new DeviceKey("hid:FAKE:0001:0:0");
    }

    public DeviceKey Key { get; }
    public string DriverId => "fake";
    public LightingDeviceCapabilities Capabilities { get; init; } = LightingDeviceCapabilities.PerKey;
    public Func<string, bool>? InterfacePathFilter { get; set; }
    public IFirmwareController? Firmware { get; set; }
    public bool FailWrites { get; set; }
    public bool FailHandBack { get; set; }
    public bool FailSave { get; set; }
    public int SubmitDelayMs { get; set; }
    public ManualResetEventSlim WriteEntered { get; } = new(false);

    public bool SoftwareStreaming { get { lock (_gate) return _streaming; } }
    public bool Faulted { get { lock (_gate) return _faulted; } }
    public bool Disposed { get { lock (_gate) return _disposed; } }
    public int BeginCalls => Volatile.Read(ref _beginCalls);
    public int ReenterCalls => Volatile.Read(ref _reenterCalls);
    public int StopCalls => Volatile.Read(ref _stopCalls);
    public int HandBackCalls => Volatile.Read(ref _handBackCalls);
    public int SubmitCalls => Volatile.Read(ref _submitCalls);
    public int SaveCalls => Volatile.Read(ref _saveCalls);
    public int DisposeCalls => Volatile.Read(ref _disposeCalls);
    public bool LastSavedPersist { get; private set; }
    public LinearRgba[]? LastSavedFrame { get; private set; }
    public LinearRgba[]? LastSubmittedFrame { get; private set; }

    public void MarkFaulted()
    {
        lock (_gate) _faulted = true;
    }

    public bool BeginSoftwareStreaming()
    {
        Interlocked.Increment(ref _beginCalls);
        lock (_gate)
        {
            if (_faulted) return false;
            _streaming = true;
            return true;
        }
    }

    public bool ReenterSoftwareStreaming()
    {
        Interlocked.Increment(ref _reenterCalls);
        lock (_gate)
        {
            if (_faulted) return false;
            _streaming = true;
            return true;
        }
    }

    public void StopSoftwareStreaming()
    {
        Interlocked.Increment(ref _stopCalls);
        lock (_gate) _streaming = false;
    }

    public bool HandBackToFirmware()
    {
        Interlocked.Increment(ref _handBackCalls);
        lock (_gate)
        {
            if (FailHandBack) return false;
            _streaming = false;
            return true;
        }
    }

    public bool SubmitFrame(ReadOnlySpan<LinearRgba> pixels)
    {
        WriteEntered.Set();
        int delay = SubmitDelayMs;
        if (delay > 0) Thread.Sleep(delay);
        lock (_gate)
        {
            Interlocked.Increment(ref _submitCalls);
            if (_faulted || FailWrites)
            {
                _faulted = true;
                return false;
            }
            LastSubmittedFrame = pixels.ToArray();
            return true;
        }
    }

    public bool SaveStaticFrame(ReadOnlySpan<LinearRgba> pixels, bool persist)
    {
        Interlocked.Increment(ref _saveCalls);
        lock (_gate)
        {
            LastSavedPersist = persist;
            LastSavedFrame = pixels.ToArray();
            if (FailSave) return false;
        }
        if (Firmware is FakeFirmwareController firmware) firmware.MarkCustomActive();
        return true;
    }

    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCalls);
        lock (_gate)
        {
            _disposed = true;
            _streaming = false;
        }
    }
}

internal sealed class FakeFirmwareController : IFirmwareController
{
    private readonly object _gate = new();
    private FirmwareState _state = null!;
    private int _switchCalls;

    public required FirmwareState State { get => _state; init => _state = value; }
    public HardwareCapabilityReport Capabilities { get; init; } = new(HwCapability.PerKey, true, true, true, false);
    public HashSet<string> FailPresets { get; } = new(StringComparer.Ordinal);
    public int SwitchCalls => Volatile.Read(ref _switchCalls);
    public bool LastPersist { get; private set; }

    public bool SwitchPreset(string presetId, bool persist)
    {
        Interlocked.Increment(ref _switchCalls);
        LastPersist = persist;
        lock (_gate)
        {
            if (FailPresets.Contains(presetId)) return false;
            if (!_state.Presets.Any(p => p.Id == presetId)) return false;
            _state = _state with { ActivePreset = presetId };
            return true;
        }
    }

    public void MarkCustomActive()
    {
        lock (_gate)
        {
            var custom = _state.Presets.FirstOrDefault(p => p.IsCustom);
            if (custom != null) _state = _state with { ActivePreset = custom.Id };
        }
    }
}
