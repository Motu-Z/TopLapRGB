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
    private int _handBackBestEffortCalls;
    private int _submitCalls;
    private int _saveCalls;
    private int _disposeCalls;

    public FakeLightingDevice(IFirmwareController? firmware = null, string? key = null)
    {
        Firmware = firmware;
        Key = new DeviceKey(key ?? "hid:FAKE:0001:0:0");
    }

    public DeviceKey Key { get; }
    public string DriverId => "fake";
    public DeviceCapabilities Capabilities { get; init; } = DeviceCapabilities.PerKey;
    public Func<string, bool>? InterfacePathFilter { get; set; }
    public IFirmwareController? Firmware { get; set; }
    public bool FailWrites { get; set; }
    public bool FailHandBack { get; set; }
    public bool FailBestEffort { get; set; }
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
    public int HandBackBestEffortCalls => Volatile.Read(ref _handBackBestEffortCalls);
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

    public bool HandBackBestEffort()
    {
        Interlocked.Increment(ref _handBackBestEffortCalls);
        lock (_gate)
        {
            if (FailBestEffort) return false;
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

internal sealed class FakeRawDevice : ILightingDevice, IRawSlotTestable
{
    private readonly object _gate = new();
    private bool _streaming;
    private bool _faulted;
    private int _submitCalls;
    private int _rawWrites;
    private int _overrideApplyCalls;
    private IReadOnlyDictionary<string, int> _overrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    public FakeRawDevice(string key, DeviceCapabilities capabilities, IFirmwareController? firmware = null)
    {
        Key = new DeviceKey(key);
        Capabilities = capabilities;
        Firmware = firmware;
    }

    public DeviceKey Key { get; }
    public string DriverId => "fake-raw";
    public DeviceCapabilities Capabilities { get; }
    public IFirmwareController? Firmware { get; set; }
    public bool FailWrites { get; set; }
    public bool SoftwareStreaming { get { lock (_gate) return _streaming; } }
    public bool Faulted { get { lock (_gate) return _faulted; } }
    public int SubmitCalls => Volatile.Read(ref _submitCalls);
    public int RawWrites => Volatile.Read(ref _rawWrites);
    public int OverrideApplyCalls => Volatile.Read(ref _overrideApplyCalls);
    public IReadOnlyDictionary<string, int> LastOverrides { get { lock (_gate) return new Dictionary<string, int>(_overrides, StringComparer.OrdinalIgnoreCase); } }
    public int RawFrameSize => 512;
    public int RawSlotStride => 4;
    public int RawFirstSlotOffset => 1;

    public bool BeginSoftwareStreaming()
    {
        lock (_gate)
        {
            if (_faulted) return false;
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
            _streaming = false;
            return true;
        }
    }

    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame)
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _submitCalls);
            if (_faulted || FailWrites)
            {
                _faulted = true;
                return false;
            }
            return true;
        }
    }

    public IReadOnlyDictionary<string, int> GetReferenceKeyMap() =>
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Esc"] = 21 };

    public IReadOnlySet<int> GetReferenceMirrorOffsets() => new HashSet<int>();

    public IReadOnlyDictionary<string, int> GetKeyMapForLayout(KeyboardLayout layout)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int offset = 21;
        foreach (var led in layout.Leds)
        {
            map[led.Id] = offset;
            offset += 2;
            if (offset >= RawFrameSize) break;
        }
        return map;
    }

    public IReadOnlySet<int> GetMirrorOffsetsForLayout(KeyboardLayout layout) => new HashSet<int>();

    public bool TryWriteRawSlotFrame(ReadOnlySpan<byte> rawFrame)
    {
        Interlocked.Increment(ref _rawWrites);
        lock (_gate) return _streaming;
    }

    public void ApplyKeyOverrides(IReadOnlyDictionary<string, int> overrides)
    {
        Interlocked.Increment(ref _overrideApplyCalls);
        lock (_gate) _overrides = new Dictionary<string, int>(overrides, StringComparer.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _streaming = false;
        }
    }
}

internal sealed class FakeRecoveryLightingDevice : ILightingDevice, IDeviceIdleControl, IDeviceMaintenance, IRawSlotTestable
{
    private readonly object _gate = new();
    private bool _streaming;
    private bool _idleSleeping;
    private int _submitCalls;
    private int _exitIdleCalls;
    private int _enterIdleCalls;
    private int _handBackCalls;
    private int _rawWrites;
    private int _applyOverrideCalls;
    private IReadOnlyDictionary<string, int> _overrides = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    public DeviceKey Key { get; } = new("hid:FAKE:0002:0:0");
    public string DriverId => "fake-recovery";
    public DeviceCapabilities Capabilities { get; } = new(
        HwCapability.PerKey, 0, DeviceFormFactor.Keyboard, SupportsCalibration: true, SupportsIdleControl: true);
    public bool Faulted => false;
    public bool SoftwareStreaming { get { lock (_gate) return _streaming; } }
    public bool IsIdleSleeping { get { lock (_gate) return _idleSleeping; } }
    public int SubmitCalls => Volatile.Read(ref _submitCalls);
    public int ExitIdleCalls => Volatile.Read(ref _exitIdleCalls);
    public int EnterIdleCalls => Volatile.Read(ref _enterIdleCalls);
    public int HandBackCalls => Volatile.Read(ref _handBackCalls);
    public int RawWrites => Volatile.Read(ref _rawWrites);
    public int ApplyOverrideCalls => Volatile.Read(ref _applyOverrideCalls);
    public IReadOnlyDictionary<string, int> LastOverrides => _overrides;
    public int RawFrameSize => 512;
    public int RawSlotStride => 4;
    public int RawFirstSlotOffset => 1;

    public bool BeginSoftwareStreaming()
    {
        lock (_gate)
        {
            _streaming = true;
            _idleSleeping = false;
            return true;
        }
    }

    public bool ReenterSoftwareStreaming() => BeginSoftwareStreaming();

    public void StopSoftwareStreaming()
    {
        lock (_gate)
        {
            _streaming = false;
        }
    }

    public bool HandBackToFirmware()
    {
        Interlocked.Increment(ref _handBackCalls);
        lock (_gate)
        {
            _idleSleeping = false;
            _streaming = false;
        }
        return true;
    }

    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame)
    {
        Interlocked.Increment(ref _submitCalls);
        return true;
    }

    public bool TryWriteRawSlotFrame(ReadOnlySpan<byte> rawFrame)
    {
        Interlocked.Increment(ref _rawWrites);
        lock (_gate) return _streaming;
    }

    public IReadOnlyDictionary<string, int> GetReferenceKeyMap() =>
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Esc"] = 21 };

    public IReadOnlySet<int> GetReferenceMirrorOffsets() => new HashSet<int>();

    public IReadOnlyDictionary<string, int> GetKeyMapForLayout(KeyboardLayout layout) =>
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Esc"] = 21 };

    public void ApplyKeyOverrides(IReadOnlyDictionary<string, int> overrides)
    {
        Interlocked.Increment(ref _applyOverrideCalls);
        _overrides = new Dictionary<string, int>(overrides, StringComparer.OrdinalIgnoreCase);
    }

    public DeviceMaintenanceResult Maintain(out int brightnessPercent)
    {
        brightnessPercent = -1;
        return DeviceMaintenanceResult.Ok;
    }

    public void NotifyPowerSourceChanged()
    {
    }

    public bool TryEnterIdleSleep()
    {
        Interlocked.Increment(ref _enterIdleCalls);
        lock (_gate)
        {
            if (_idleSleeping) return false;
            _streaming = false;
            _idleSleeping = true;
            return true;
        }
    }

    public bool ExitIdleSleep()
    {
        Interlocked.Increment(ref _exitIdleCalls);
        lock (_gate)
        {
            if (!_idleSleeping) return false;
            _idleSleeping = false;
            _streaming = true;
            return true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _streaming = false;
            _idleSleeping = false;
        }
    }
}

internal sealed class FakeInputDeviceStatus : IInputDeviceStatus
{
    public volatile int Devices = 1;
    public volatile bool Alive = true;
    public int InputDeviceCount => Devices;
    public bool IsListenerAlive => Alive;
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

internal sealed class FakeTuningFirmwareController : IFirmwareController, IFirmwareTuning
{
    private readonly object _gate = new();
    private FirmwareState _state;
    private FirmwareTuning _tuning = new(true, 1, 4, true, 0, 4, true, "#ff0000", true, false);

    public FakeTuningFirmwareController(FirmwareState state) => _state = state;

    public HardwareCapabilityReport Capabilities { get; } = new(HwCapability.PerKey, true, false, true, false);
    public FirmwareState State { get { lock (_gate) return _state; } }
    public FirmwareTuning Tuning { get { lock (_gate) return _tuning; } }
    public bool FailWrites { get; set; }
    public int BrightnessCalls { get; private set; }
    public int SpeedCalls { get; private set; }
    public int ColorCalls { get; private set; }
    public int MixCalls { get; private set; }

    public bool SwitchPreset(string presetId, bool persist)
    {
        lock (_gate)
        {
            if (!_state.Presets.Any(p => p.Id == presetId)) return false;
            _state = _state with { ActivePreset = presetId };
            return true;
        }
    }

    public bool SetBrightness(int level)
    {
        lock (_gate)
        {
            BrightnessCalls++;
            if (FailWrites) return false;
            _tuning = _tuning with { Brightness = level };
            return true;
        }
    }

    public bool SetSpeed(int level)
    {
        lock (_gate)
        {
            SpeedCalls++;
            if (FailWrites) return false;
            _tuning = _tuning with { Speed = level };
            return true;
        }
    }

    public bool SetColor(string hexColor)
    {
        lock (_gate)
        {
            ColorCalls++;
            if (FailWrites) return false;
            _tuning = _tuning with { Color = hexColor.ToLowerInvariant(), Mix = false };
            return true;
        }
    }

    public bool SetMix(bool enabled)
    {
        lock (_gate)
        {
            MixCalls++;
            if (FailWrites) return false;
            _tuning = _tuning with { Mix = enabled };
            return true;
        }
    }
}
