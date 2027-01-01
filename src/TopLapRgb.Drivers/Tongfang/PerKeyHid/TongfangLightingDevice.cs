using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

public sealed class TongfangLightingDevice : ILightingDevice, IRawSlotTestable, IDeviceIdleControl, IDeviceMaintenance
{
    public const string Id = "tongfang-hid-keyboard";

    private readonly KeyboardLayout _layout;
    private readonly TongfangKeyboard _keyboard;
    private readonly TongfangOutputPipeline _pipeline;
    private readonly KeyOverrideStore _overrideStore;
    private TongfangSlotProfile _profile;
    private IReadOnlyDictionary<string, int> _keyOverrides;

    public TongfangLightingDevice(KeyboardLayout layout, TongfangKeyboard keyboard, DeviceKey key,
        HwCapability capability = HwCapability.PerKey, KeyOverrideStore? overrideStore = null, string? deviceName = null)
    {
        _layout = layout;
        _keyboard = keyboard;
        Key = key;
        _overrideStore = overrideStore ?? KeyOverrideStore.Default;
        _keyOverrides = TongfangKeyMap.SanitizeOverrides(_overrideStore.Load(key));
        _pipeline = new TongfangOutputPipeline(layout, capability, keyboard, keyOverrides: _keyOverrides);
        _profile = TongfangKeyMap.ForLayout(layout, _keyOverrides);
        Capabilities = new DeviceCapabilities(
            capability,
            capability switch
            {
                HwCapability.PerKey => 0,
                HwCapability.FourZone => 4,
                HwCapability.OneZone => 1,
                _ => 0,
            },
            DeviceFormFactor.Keyboard,
            IsBuiltIn: true,
            SupportsCalibration: true,
            SupportsFirmwareRead: keyboard.State.CanRead,
            SupportsFirmwarePersist: keyboard.State.CanWritePersist,
            SupportsIdleControl: true,
            SupportsLayers: true,
            SupportsMask: true,
            DefaultName: string.IsNullOrWhiteSpace(deviceName) ? "ITE Keyboard" : deviceName.Trim());
    }

    public DeviceKey Key { get; }
    public string DriverId => Id;
    public bool SoftwareStreaming => _keyboard.SoftwareStreaming;
    public bool Faulted => _keyboard.Faulted;
    public DeviceCapabilities Capabilities { get; }
    public Func<string, bool>? InterfacePathFilter => TongfangHidFilter.Matches;
    public IFirmwareController? Firmware => _keyboard;

    public bool BeginSoftwareStreaming() => _keyboard.BeginSoftwareStreaming();
    public bool ReenterSoftwareStreaming() => _keyboard.ReenterSoftwareStreaming();
    public void StopSoftwareStreaming() => _keyboard.StopSoftwareStreaming();
    public bool HandBackToFirmware() => _keyboard.HandBackToFirmware();
    public bool IsIdleSleeping => _keyboard.IsIdleSleeping;

    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame)
    {
        if (_pipeline.Submit(frame)) return true;
        if (_keyboard.OutcomeUnknown)
            throw new CommandOutcomeUnknownException("键盘写入结果不确定，等待设备回读对账");
        return false;
    }

    public DeviceMaintenanceResult Maintain(out int brightnessPercent) => _keyboard.Maintain(out brightnessPercent);
    public void NotifyPowerSourceChanged() => _keyboard.NotifyPowerSourceChanged();
    public bool TryEnterIdleSleep() => _keyboard.TryEnterIdleSleep();
    public bool ExitIdleSleep() => _keyboard.ExitIdleSleep();

    public bool SaveStaticFrame(ReadOnlySpan<LinearRgba> frame, bool persist)
    {
        var buffer = new byte[TongfangIds.FrameSize];
        _pipeline.Encoder.EncodePerKey(frame, buffer);
        return _keyboard.SaveStaticFrame(buffer, persist);
    }

    public int RawFrameSize => TongfangIds.FrameSize;
    public int RawSlotStride => 4;
    public int RawFirstSlotOffset => 1;
    public byte FirmwareVersion => _keyboard.FirmwareVersion;
    byte? IRawSlotTestable.FirmwareVersion => FirmwareVersion;

    public bool TryWriteRawSlotFrame(ReadOnlySpan<byte> rawFrame)
    {
        if (rawFrame.Length != TongfangIds.FrameSize) return false;
        if (!_keyboard.SoftwareStreaming && !_keyboard.BeginSoftwareStreaming())
            return false;
        return _keyboard.WriteSoftwareFrame(rawFrame);
    }

    public IReadOnlyDictionary<string, int> GetReferenceKeyMap()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string keyId in _profile.KeyIds)
        {
            if (_profile.TryGetOffset(keyId, out int offset))
                map.TryAdd(keyId, offset);
        }
        return map;
    }

    public IReadOnlySet<int> GetReferenceMirrorOffsets() => new HashSet<int>(_profile.Mirrors.Values.SelectMany(t => t));

    public IReadOnlyDictionary<string, int> GetKeyMapForLayout(KeyboardLayout layout) =>
        TongfangKeyMap.BuildKeyMap(layout, _keyOverrides);

    public IReadOnlySet<int> GetMirrorOffsetsForLayout(KeyboardLayout layout) =>
        new HashSet<int>(TongfangKeyMap.ForLayout(layout, _keyOverrides).Mirrors.Values.SelectMany(t => t));

    public void ApplyKeyOverrides(IReadOnlyDictionary<string, int> overrides)
    {
        _keyOverrides = TongfangKeyMap.SanitizeOverrides(overrides);
        _profile = TongfangKeyMap.ForLayout(_layout, _keyOverrides);
        _pipeline.ReloadKeyOverrides(_keyOverrides);
    }

    public bool HandBackBestEffort() => _keyboard.HandBackBestEffort();

    public void Dispose() => _keyboard.Dispose();
}
