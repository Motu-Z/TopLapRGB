using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Rk;

/// <summary>RK R98 RGB 2.0 外接键盘：逐键流写入 Gaoshou 自定义模式，并暴露固件内置灯效预设。</summary>
public sealed class RkLightingDevice : ILightingDevice, IFrameWritePolicy, IRawSlotTestable
{
    public const string Id = "rk-r98-ansi";
    // 配置块连续写入需 ≥60 ms，25 ms 时第二次写入会被固件丢弃。
    private const int ProfileIoDelayMs = 80;
    private const int FrameDelayMs = 25;
    internal const int WirelessMaxFps = 4;
    // 2.4G 链路逐包 ACK：通道差 ≤ 容差的底噪/微抖不重发，心跳周期内整帧重发兜底。
    internal const int WirelessFrameTolerance = 4;
    internal const int WirelessHeartbeatSeconds = 4;
    private readonly bool _wireless;
    private readonly KeyboardLayout _layout;
    private const int BrightnessMax = RkProtocol.ModeParamBrightnessMax;
    private const int SpeedMax = RkProtocol.ModeParamSpeedMax;

    private static readonly IReadOnlySet<int> NoMirrorOffsets = new HashSet<int>();

    private readonly IHidChannel _channel;
    private readonly IRkTransport _transport;
    private readonly int[] _ledToSlot;
    private readonly uint[,] _modeColors = CreateDefaultColors();
    private readonly RkFirmwareController _firmware;
    private readonly object _gate = new();
    private readonly byte[] _baseProfile = new byte[RkProtocol.LedProfileSize];
    private IReadOnlyDictionary<string, int> _keyOverrides;
    private bool _initialized;
    private bool _hasProfileSnapshot;
    private bool _profileModified;
    private bool _streaming;
    private bool _customMode;
    private bool _faulted;
    private bool _disposed;

    internal RkLightingDevice(DeviceKey key, IHidChannel channel, KeyboardLayout layout, int featureReportLength, string? deviceName = null, KeyOverrideStore? overrideStore = null)
        : this(key, channel, layout, new RkFeatureTransport(channel, featureReportLength), deviceName, overrideStore: overrideStore)
    {
    }

    internal RkLightingDevice(DeviceKey key, IHidChannel channel, KeyboardLayout layout, IRkTransport transport, string? deviceName = null, int? maxFps = null, bool wireless = false, KeyOverrideStore? overrideStore = null)
    {
        Key = key;
        _wireless = wireless;
        _layout = layout;
        _channel = channel;
        _transport = transport;
        _keyOverrides = RkKeyMap.SanitizeOverrides((overrideStore ?? KeyOverrideStore.Default).Load(key));
        _ledToSlot = RkKeyMap.ForLayout(layout, _keyOverrides);
        _firmware = new RkFirmwareController(this);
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
            DefaultName: string.IsNullOrWhiteSpace(deviceName) ? "RK R98 Keyboard" : deviceName.Trim(),
            MaxFps: maxFps);
    }

    internal static RkLightingDevice CreateWireless(DeviceKey key, IHidChannel channel, KeyboardLayout layout, string? deviceName = null) =>
        new(key, channel, layout, new RkWirelessTransport(channel), deviceName, WirelessMaxFps, wireless: true);

    public int FrameToleranceRgb => _wireless ? WirelessFrameTolerance : 0;
    public int FrameHeartbeatSeconds => _wireless ? WirelessHeartbeatSeconds : 0;

    public DeviceKey Key { get; }
    public string DriverId => Id;
    public DeviceCapabilities Capabilities { get; }
    public IFirmwareController? Firmware => _firmware;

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
            if (!_customMode)
            {
                if (!EnterCustomModeLocked()) return false;
            }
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
        lock (_gate) return RestoreProfileLocked(ProfileIoDelayMs, verify: true);
    }

    public bool HandBackBestEffort()
    {
        lock (_gate) return RestoreProfileLocked(0, verify: false);
    }

    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame)
    {
        lock (_gate)
        {
            if (_disposed || _faulted) return false;
            if (!_streaming || !_customMode || !_initialized) return false;
            Span<byte> payload = stackalloc byte[RkProtocol.GameColorPayloadSize];
            RkProtocol.BuildGameColorPayload(frame, _ledToSlot, payload);
            if (!_transport.SendColors(payload, FrameDelayMs))
            {
                FaultLocked();
                return false;
            }
            return true;
        }
    }

    internal bool SwitchBuiltInMode(byte mode, string presetId)
    {
        lock (_gate)
        {
            if (_disposed || _faulted) return false;
            if (!EnsureInitializedLocked()) { FaultLocked(); return false; }
            _streaming = false;
            _customMode = false;
            _profileModified = false;
            if (!RkProtocol.HasValidSignature(_baseProfile)) return false;
            byte[] target = (byte[])_baseProfile.Clone();
            target[RkProtocol.ProfileGaoshouOffset] = 0;
            target[RkProtocol.ProfileModeOffset] = mode;
            if (!_transport.WriteProfile(target, ProfileIoDelayMs))
            {
                FaultLocked();
                return false;
            }
            Array.Copy(target, _baseProfile, target.Length);
            _firmware.SetActivePreset(presetId);
            SyncFirmwareParamsLocked();
            return true;
        }
    }

    private FirmwareEffectParams? BuildCurrentParamsLocked()
    {
        if (_disposed || _faulted || _customMode || !_initialized || !RkProtocol.HasValidSignature(_baseProfile)) return null;
        byte mode = _baseProfile[RkProtocol.ProfileModeOffset];
        bool brightnessSupported = RkBuiltInEffects.SupportsBrightness(mode);
        bool speedSupported = RkBuiltInEffects.SupportsSpeed(mode);
        bool colorSupported = RkBuiltInEffects.SupportsColor(mode);
        if (!brightnessSupported && !speedSupported && !colorSupported) return null;
        int? brightness = null;
        if (brightnessSupported && mode >= 1 && mode <= RkProtocol.ProfileModeParamCount)
            brightness = Math.Clamp((int)_baseProfile[RkProtocol.ModeBrightnessOffset(mode)], 0, BrightnessMax) * 25;
        int? speed = null;
        if (speedSupported)
        {
            int offset = RkProtocol.ModeSpeedOffset(mode);
            byte nibble = (byte)((_baseProfile[offset] >> 4) & 0x0F);
            int level = nibble is >= 1 and <= SpeedMax + 1 ? nibble - 1 : SpeedMax;
            speed = RkFirmwareController.LevelToSpeedValue(level);
        }
        IReadOnlyList<RgbColor>? colors = null;
        bool? mix = null;
        if (colorSupported && mode >= 1 && mode <= RkProtocol.ColorTableModeCount)
        {
            var palette = new RgbColor[RkProtocol.ColorTableColorSlots];
            for (int i = 0; i < palette.Length; i++)
            {
                uint c = _modeColors[mode - 1, i];
                palette[i] = new RgbColor((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF));
            }
            colors = palette;
            if (RkBuiltInEffects.SupportsMix(mode))
                mix = (_baseProfile[RkProtocol.ModeSpeedOffset(mode)] & 0x0F) == 7;
        }
        return new FirmwareEffectParams(brightness, speed, null, colors, mix);
    }

    private void SyncFirmwareParamsLocked() => _firmware.SetCurrentParams(BuildCurrentParamsLocked());

    internal bool SetBrightnessLevel(int level)
    {
        lock (_gate)
        {
            if (_disposed || _faulted || _customMode) return false;
            if (!EnsureInitializedLocked()) { FaultLocked(); return false; }
            if (!RkProtocol.HasValidSignature(_baseProfile)) return false;
            byte mode = _baseProfile[RkProtocol.ProfileModeOffset];
            if (!RkBuiltInEffects.SupportsBrightness(mode)) return false;
            if (mode < 1 || mode > RkProtocol.ProfileModeParamCount) return false;
            byte[] target = (byte[])_baseProfile.Clone();
            target[RkProtocol.ModeBrightnessOffset(mode)] = (byte)Math.Clamp(level, 0, BrightnessMax);
            if (!_transport.WriteProfile(target, ProfileIoDelayMs))
            {
                FaultLocked();
                return false;
            }
            Array.Copy(target, _baseProfile, target.Length);
            SyncFirmwareParamsLocked();
            return true;
        }
    }

    internal bool SetSpeedLevel(int level)
    {
        lock (_gate)
        {
            if (_disposed || _faulted || _customMode) return false;
            if (!EnsureInitializedLocked()) { FaultLocked(); return false; }
            if (!RkProtocol.HasValidSignature(_baseProfile)) return false;
            byte mode = _baseProfile[RkProtocol.ProfileModeOffset];
            if (!RkBuiltInEffects.SupportsSpeed(mode)) return false;
            if (mode < 1 || mode > RkProtocol.ProfileModeParamCount) return false;
            int offset = RkProtocol.ModeSpeedOffset(mode);
            if (offset >= RkProtocol.ProfileSignatureOffset) return false;
            byte[] target = (byte[])_baseProfile.Clone();
            target[offset] = (byte)((target[offset] & 0x0F) | ((Math.Clamp(level, 0, SpeedMax) + 1) << 4));
            if (!_transport.WriteProfile(target, ProfileIoDelayMs))
            {
                FaultLocked();
                return false;
            }
            Array.Copy(target, _baseProfile, target.Length);
            SyncFirmwareParamsLocked();
            return true;
        }
    }

    internal bool SetColor(RgbColor color)
    {
        lock (_gate)
        {
            if (_disposed || _faulted || _customMode) return false;
            if (!EnsureInitializedLocked()) { FaultLocked(); return false; }
            if (!RkProtocol.HasValidSignature(_baseProfile)) return false;
            byte mode = _baseProfile[RkProtocol.ProfileModeOffset];
            if (!RkBuiltInEffects.SupportsColor(mode)) return false;
            if (mode < 1 || mode > RkProtocol.ColorTableModeCount) return false;
            byte[] target = (byte[])_baseProfile.Clone();
            int speedOffset = RkProtocol.ModeSpeedOffset(mode);
            target[speedOffset] = (byte)(target[speedOffset] & 0xF0);
            if (!_transport.WriteProfile(target, ProfileIoDelayMs))
            {
                FaultLocked();
                return false;
            }
            Array.Copy(target, _baseProfile, target.Length);
            uint old = _modeColors[mode - 1, 0];
            _modeColors[mode - 1, 0] = PackColor(color);
            if (!_transport.SendColorTable(BuildColorTable(), ProfileIoDelayMs))
            {
                _modeColors[mode - 1, 0] = old;
                FaultLocked();
                return false;
            }
            SyncFirmwareParamsLocked();
            return true;
        }
    }

    internal bool SetMix(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed || _faulted || _customMode) return false;
            if (!EnsureInitializedLocked()) { FaultLocked(); return false; }
            if (!RkProtocol.HasValidSignature(_baseProfile)) return false;
            byte mode = _baseProfile[RkProtocol.ProfileModeOffset];
            if (!RkBuiltInEffects.SupportsMix(mode)) return false;
            if (mode < 1 || mode > RkProtocol.ProfileModeParamCount) return false;
            int offset = RkProtocol.ModeSpeedOffset(mode);
            byte[] target = (byte[])_baseProfile.Clone();
            target[offset] = (byte)((target[offset] & 0xF0) | (enabled ? 7 : 0));
            if (!_transport.WriteProfile(target, ProfileIoDelayMs))
            {
                FaultLocked();
                return false;
            }
            Array.Copy(target, _baseProfile, target.Length);
            SyncFirmwareParamsLocked();
            return true;
        }
    }

    internal bool SetPalette(IReadOnlyList<RgbColor> colors)
    {
        if (colors.Count == 0) return false;
        lock (_gate)
        {
            if (_disposed || _faulted || _customMode) return false;
            if (!EnsureInitializedLocked()) { FaultLocked(); return false; }
            if (!RkProtocol.HasValidSignature(_baseProfile)) return false;
            byte mode = _baseProfile[RkProtocol.ProfileModeOffset];
            if (!RkBuiltInEffects.SupportsColor(mode)) return false;
            if (mode < 1 || mode > RkProtocol.ColorTableModeCount) return false;
            int count = Math.Min(colors.Count, RkProtocol.ColorTableColorSlots);
            var backup = new uint[count];
            for (int i = 0; i < count; i++)
            {
                backup[i] = _modeColors[mode - 1, i];
                _modeColors[mode - 1, i] = PackColor(colors[i]);
            }
            if (!_transport.SendColorTable(BuildColorTable(), ProfileIoDelayMs))
            {
                for (int i = 0; i < count; i++) _modeColors[mode - 1, i] = backup[i];
                FaultLocked();
                return false;
            }
            SyncFirmwareParamsLocked();
            return true;
        }
    }

    private static uint PackColor(RgbColor c) => (uint)(c.R | (c.G << 8) | (c.B << 16));

    private byte[] BuildColorTable()
    {
        byte[] table = new byte[RkProtocol.ColorTableSize];
        for (int mode = 1; mode <= RkProtocol.ColorTableModeCount; mode++)
        {
            int entry = mode * RkProtocol.ColorTableEntryBytes;
            for (int slot = 0; slot < RkProtocol.ColorTableColorSlots; slot++)
            {
                uint color = _modeColors[mode - 1, slot];
                int offset = entry + slot * 3;
                table[offset] = (byte)(color >> 8);
                table[offset + 1] = (byte)color;
                table[offset + 2] = (byte)(color >> 16);
            }
        }
        return table;
    }

    private static uint[,] CreateDefaultColors()
    {
        uint[] palette = [0x000000FF, 0x0000FF00, 0x00FF0000, 0x0000FFFF, 0x00FF00FF, 0x00FFFF00, 0x00FFFFFF];
        var colors = new uint[RkProtocol.ColorTableModeCount, RkProtocol.ColorTableColorSlots];
        for (int mode = 0; mode < RkProtocol.ColorTableModeCount; mode++)
        {
            for (int slot = 0; slot < palette.Length; slot++) colors[mode, slot] = palette[slot];
        }
        return colors;
    }

    public bool SaveStaticFrame(ReadOnlySpan<LinearRgba> frame, bool persist) => false;

    // 校准与键位覆盖使用虚拟交错槽位模型（每槽 RGB 三字节）；写入前按平面布局转换成协议负载。
    public int RawFrameSize => RkProtocol.GameColorPayloadSize;
    public int RawSlotStride => 3;
    public int RawFirstSlotOffset => 0;

    public bool TryWriteRawSlotFrame(ReadOnlySpan<byte> rawFrame)
    {
        if (rawFrame.Length != RawFrameSize) return false;
        Span<byte> payload = stackalloc byte[RkProtocol.GameColorPayloadSize];
        payload.Clear();
        for (int slot = 0; slot < RkProtocol.MaxLedSlots; slot++)
        {
            payload[RkProtocol.ColorPlaneRed * RkProtocol.MaxLedSlots + slot] = rawFrame[slot * 3];
            payload[RkProtocol.ColorPlaneGreen * RkProtocol.MaxLedSlots + slot] = rawFrame[slot * 3 + 1];
            payload[RkProtocol.ColorPlaneBlue * RkProtocol.MaxLedSlots + slot] = rawFrame[slot * 3 + 2];
        }
        lock (_gate)
        {
            if (_disposed || _faulted) return false;
            if (!_customMode && !EnterCustomModeLocked()) return false;
            if (!_transport.SendColors(payload, FrameDelayMs))
            {
                FaultLocked();
                return false;
            }
            return true;
        }
    }

    public IReadOnlyDictionary<string, int> GetReferenceKeyMap() => RkKeyMap.BuildReferenceSlotMap();

    public IReadOnlySet<int> GetReferenceMirrorOffsets() => NoMirrorOffsets;

    public IReadOnlyDictionary<string, int> GetKeyMapForLayout(KeyboardLayout layout)
    {
        IReadOnlyDictionary<string, int> overrides;
        lock (_gate) overrides = new Dictionary<string, int>(_keyOverrides, StringComparer.OrdinalIgnoreCase);
        return RkKeyMap.BuildKeyMap(layout, overrides);
    }

    public IReadOnlySet<int> GetMirrorOffsetsForLayout(KeyboardLayout layout) => GetReferenceMirrorOffsets();

    public void ApplyKeyOverrides(IReadOnlyDictionary<string, int> overrides)
    {
        lock (_gate)
        {
            _keyOverrides = RkKeyMap.SanitizeOverrides(overrides);
            var map = RkKeyMap.ForLayout(_layout, _keyOverrides);
            Array.Copy(map, _ledToSlot, _ledToSlot.Length);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _streaming = false;
            _firmware.SetCurrentParams(null);
            try { _channel.Dispose(); } catch { }
        }
    }

    private bool RestoreProfileLocked(int delayMs, bool verify)
    {
        if (_disposed) return false;
        _streaming = false;
        if (!_customMode) return true;
        bool ok = true;
        if (_profileModified && _hasProfileSnapshot)
        {
            ok = _transport.WriteProfile(_baseProfile, delayMs);
            // 交回固件后按同一命令回读配置块比对；等固件落盘再读，回读不符一律 fail-closed。
            if (ok && verify)
            {
                Thread.Sleep(delayMs);
                ok = VerifyProfileRestoredLocked();
            }
            if (ok) _firmware.SetActivePreset(ActivePresetFromProfile(_baseProfile));
        }
        if (!ok) return false;
        _customMode = false;
        _profileModified = false;
        SyncFirmwareParamsLocked();
        return true;
    }

    private bool VerifyProfileRestoredLocked()
    {
        byte[] readback = new byte[RkProtocol.LedProfileSize];
        if (!_transport.ReadProfile(readback)) return false;
        return readback.AsSpan().SequenceEqual(_baseProfile);
    }

    private static string? ActivePresetFromProfile(ReadOnlySpan<byte> profile) =>
        profile[RkProtocol.ProfileGaoshouOffset] == 0
            ? RkBuiltInEffects.PresetIdForMode(profile[RkProtocol.ProfileModeOffset])
            : null;

    private void FaultLocked()
    {
        _faulted = true;
        _streaming = false;
        _firmware.SetCurrentParams(null);
    }

    private bool EnterCustomModeLocked()
    {
        if (!EnsureInitializedLocked()) { FaultLocked(); return false; }
        if (RkProtocol.HasValidSignature(_baseProfile))
        {
            byte[] custom = (byte[])_baseProfile.Clone();
            custom[RkProtocol.ProfileGaoshouOffset] = RkProtocol.GaoshouEnabled;
            custom[RkProtocol.ProfileModeOffset] = RkProtocol.GaoshouModeCode;
            if (!_transport.WriteProfile(custom, ProfileIoDelayMs))
            {
                FaultLocked();
                return false;
            }
            _profileModified = true;
        }
        _customMode = true;
        _firmware.SetActivePreset(null);
        SyncFirmwareParamsLocked();
        return true;
    }

    private bool EnsureInitializedLocked()
    {
        if (_initialized) return true;
        if (_disposed || !_channel.IsOpen) return false;
        if (!_transport.Initialize(_baseProfile)) return false;
        _initialized = true;
        _hasProfileSnapshot = true;
        _firmware.SetActivePreset(ActivePresetFromProfile(_baseProfile));
        SyncFirmwareParamsLocked();
        return true;
    }
}
