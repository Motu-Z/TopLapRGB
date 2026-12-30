using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Rk;

/// <summary>
/// RK R98 RGB 2.0：逐键 RGB 通过「Gaoshou（自定义逐键）」灯效的 SetGame 命令写入，
/// 每组 3 个 126 字节颜色平面（红/绿/蓝平面顺序按设备的 RGBIndex 映射）。
/// 有线（258A:0143）使用 0x208 Feature 报告，2.4G 无线（3554:FA09）使用 20 字节输入/输出报告。
/// 同时通过固件预设暴露键盘固件内置灯效（写 0x80 配置块模式字节）。
/// </summary>
public sealed class RkLightingDevice : ILightingDevice
{
    public const string Id = "rk-r98-ansi";
    /// <summary>配置块（0x04 SetLED）写入间隔：真机实测 25ms 时连续第二次写入会被固件丢弃，60ms 以上才稳定。</summary>
    private const int ProfileIoDelayMs = 80;
    private const int FrameDelayMs = 25;

    private readonly IHidChannel _channel;
    private readonly IRkTransport _transport;
    private readonly int[] _ledToSlot;
    private readonly uint[,] _modeColors = CreateDefaultColors();
    private readonly RkFirmwareController _firmware;
    private readonly object _gate = new();
    private readonly byte[] _baseProfile = new byte[RkProtocol.LedProfileSize];
    private bool _initialized;
    private bool _hasProfileSnapshot;
    private bool _profileModified;
    private bool _streaming;
    private bool _customMode;
    private bool _faulted;
    private bool _disposed;
    private long _tuningInitFailedMs;

    internal RkLightingDevice(DeviceKey key, IHidChannel channel, KeyboardLayout layout, int featureReportLength, string? deviceName = null)
        : this(key, channel, layout, new RkFeatureTransport(channel, featureReportLength), deviceName)
    {
    }

    internal RkLightingDevice(DeviceKey key, IHidChannel channel, KeyboardLayout layout, IRkTransport transport, string? deviceName = null)
    {
        Key = key;
        _channel = channel;
        _transport = transport;
        _ledToSlot = RkKeyMap.ForLayout(layout);
        _firmware = new RkFirmwareController(this);
        Capabilities = new DeviceCapabilities(
            HwCapability.PerKey,
            0,
            DeviceFormFactor.Keyboard,
            IsBuiltIn: true,
            SupportsCalibration: false,
            SupportsFirmwareRead: false,
            SupportsFirmwarePersist: false,
            SupportsIdleControl: false,
            SupportsLayers: true,
            SupportsMask: true,
            DefaultName: string.IsNullOrWhiteSpace(deviceName) ? "RK R98 Keyboard" : deviceName.Trim());
    }

    internal static RkLightingDevice CreateWireless(DeviceKey key, IHidChannel channel, KeyboardLayout layout, string? deviceName = null) =>
        new(key, channel, layout, new RkWirelessTransport(channel), deviceName);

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
        lock (_gate) return RestoreProfileLocked(ProfileIoDelayMs);
    }

    public bool HandBackBestEffort()
    {
        lock (_gate) return RestoreProfileLocked(0);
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

    /// <summary>切换到键盘固件内置灯效：写偏移 9=0（退出逐键）、偏移 10=模式码，其余沿用快照。</summary>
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
            return true;
        }
    }

    /// <summary>读取当前固件内置灯效的可调参数；未初始化时不触发硬件 IO。</summary>
    internal bool TryGetTuning(out RkTuning tuning)
    {
        lock (_gate)
        {
            if (_disposed || _faulted || _customMode)
            {
                tuning = RkTuning.Unsupported;
                return false;
            }
            if (!_initialized)
            {
                long now = Environment.TickCount64;
                if (_tuningInitFailedMs != 0 && now - _tuningInitFailedMs < 2000)
                {
                    tuning = RkTuning.Unsupported;
                    return false;
                }
                if (!EnsureInitializedLocked())
                {
                    _tuningInitFailedMs = now;
                    tuning = RkTuning.Unsupported;
                    return false;
                }
                _tuningInitFailedMs = 0;
            }
            if (!RkProtocol.HasValidSignature(_baseProfile))
            {
                tuning = RkTuning.Unsupported;
                return false;
            }
            byte mode = _baseProfile[RkProtocol.ProfileModeOffset];
            bool light = RkBuiltInEffects.SupportsBrightness(mode);
            int brightness = 0;
            if (light && mode >= 1 && mode <= RkProtocol.ProfileModeParamCount)
            {
                int offset = RkProtocol.ModeBrightnessOffset(mode);
                brightness = Math.Clamp((int)_baseProfile[offset], 0, BrightnessMax);
            }
            bool speedSupported = RkBuiltInEffects.SupportsSpeed(mode);
            int speed = 0;
            if (speedSupported)
            {
                int offset = RkProtocol.ModeSpeedOffset(mode);
                byte nibble = (byte)((_baseProfile[offset] >> 4) & 0x0F);
                speed = nibble is >= 1 and <= SpeedMax + 1 ? nibble - 1 : SpeedMax;
            }
            bool colorSupported = RkBuiltInEffects.SupportsColor(mode);
            bool mixSupported = RkBuiltInEffects.SupportsMix(mode);
            string? color = null;
            bool mix = false;
            if (colorSupported && mode >= 1 && mode <= RkProtocol.ColorTableModeCount)
            {
                color = FormatColor(_modeColors[mode - 1, 0]);
                mix = (_baseProfile[RkProtocol.ModeSpeedOffset(mode)] & 0x0F) == 7;
            }
            tuning = new RkTuning(
                light, light ? brightness : 0, BrightnessMax,
                speedSupported, speed, SpeedMax,
                colorSupported, color, mixSupported, mixSupported && mix);
            return true;
        }
    }

    private const int BrightnessMax = RkProtocol.ModeParamBrightnessMax;
    private const int SpeedMax = RkProtocol.ModeParamSpeedMax;

    /// <summary>写入当前模式参数表首字节的亮度（0..4）。</summary>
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
            return true;
        }
    }

    /// <summary>写入当前模式参数表第二字节高 4 位的速度（1..4，保留低 4 位）。</summary>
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
            return true;
        }
    }

    /// <summary>写入当前模式的主颜色（颜色表槽 0），并自动关闭混色。</summary>
    internal bool SetColor(string hexColor)
    {
        if (!TryParseColor(hexColor, out byte r, out byte g, out byte b)) return false;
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
            _modeColors[mode - 1, 0] = (uint)(r | (g << 8) | (b << 16));
            byte[] table = BuildColorTable();
            return _transport.SendColorTable(table, ProfileIoDelayMs);
        }
    }

    /// <summary>切换混色开关：配置块速度字节低 4 位 7=混色开、0=关。</summary>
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
            return true;
        }
    }

    /// <summary>写入当前模式的 7 色槽颜色表（1 色写槽 0，多色依次写入前 N 槽），不改变混色开关。</summary>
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
            for (int i = 0; i < count; i++)
            {
                RgbColor c = colors[i];
                _modeColors[mode - 1, i] = (uint)(c.R | (c.G << 8) | (c.B << 16));
            }
            return _transport.SendColorTable(BuildColorTable(), ProfileIoDelayMs);
        }
    }

    internal RgbColor[] GetCurrentPalette()
    {
        lock (_gate)
        {
            byte mode = _baseProfile[RkProtocol.ProfileModeOffset];
            if (mode < 1 || mode > RkProtocol.ColorTableModeCount) return [];
            var colors = new RgbColor[RkProtocol.ColorTableColorSlots];
            for (int i = 0; i < colors.Length; i++)
            {
                uint c = _modeColors[mode - 1, i];
                colors[i] = new RgbColor((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF));
            }
            return colors;
        }
    }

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

    private static string FormatColor(uint color) =>
        $"#{color & 0xFF:x2}{(color >> 8) & 0xFF:x2}{(color >> 16) & 0xFF:x2}";

    private static bool TryParseColor(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string s = hex.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6) return false;
        if (!byte.TryParse(s.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out r)) return false;
        if (!byte.TryParse(s.AsSpan(2, 2), System.Globalization.NumberStyles.HexNumber, null, out g)) return false;
        if (!byte.TryParse(s.AsSpan(4, 2), System.Globalization.NumberStyles.HexNumber, null, out b)) return false;
        return true;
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

    private bool RestoreProfileLocked(int delayMs)
    {
        if (_disposed) return false;
        _streaming = false;
        if (!_customMode) return true;
        _customMode = false;
        bool ok = true;
        if (_profileModified && _hasProfileSnapshot)
        {
            ok = _transport.WriteProfile(_baseProfile, delayMs);
            if (ok) _firmware.SetActivePreset(ActivePresetFromProfile(_baseProfile));
        }
        _profileModified = false;
        return ok;
    }

    private static string? ActivePresetFromProfile(ReadOnlySpan<byte> profile) =>
        profile[RkProtocol.ProfileGaoshouOffset] == 0
            ? RkBuiltInEffects.PresetIdForMode(profile[RkProtocol.ProfileModeOffset])
            : null;

    private void FaultLocked()
    {
        _faulted = true;
        _streaming = false;
    }

    private bool EnsureInitializedLocked()
    {
        if (_initialized) return true;
        if (_disposed || !_channel.IsOpen) return false;
        if (!_transport.Initialize(_baseProfile)) return false;
        _initialized = true;
        _hasProfileSnapshot = true;
        _firmware.SetActivePreset(ActivePresetFromProfile(_baseProfile));
        return true;
    }
}

/// <summary>当前固件内置灯效的可调参数（亮度 / 速度档位从 0 起）。</summary>
internal sealed record RkTuning(
    bool BrightnessSupported,
    int Brightness,
    int BrightnessMax,
    bool SpeedSupported,
    int Speed,
    int SpeedMax,
    bool ColorSupported = false,
    string? Color = null,
    bool MixSupported = false,
    bool Mix = false)
{
    public static readonly RkTuning Unsupported = new(false, 0, 0, false, 0, 0);
}
