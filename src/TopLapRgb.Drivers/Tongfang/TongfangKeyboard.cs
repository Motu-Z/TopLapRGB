using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang.Hid;

namespace TopLapRgb.Drivers.Tongfang;

public sealed class TongfangKeyboard : IFirmwareController, IDisposable
{
    private readonly IHidChannel _channel;
    private readonly object _gate = new();
    private readonly byte[] _frameFeature;
    private readonly byte[] _report = new byte[TongfangIds.OutputReportLength];
    private readonly byte _firmwareVersion;
    private readonly FirmwareLightingReadback _initialLighting;
    private readonly HardwareCapabilityReport _capabilities;
    private FirmwareLightingReadback _lighting;
    private volatile FirmwareState _state;
    private volatile bool _software;
    private bool _disposed;

    private TongfangKeyboard(IHidChannel channel, TongfangChannels channels, byte firmwareVersion, FirmwareLightingReadback lighting)
    {
        _channel = channel;
        _firmwareVersion = firmwareVersion;
        _initialLighting = lighting;
        _lighting = lighting;
        _frameFeature = FirmwareCodec.FrameFeature();
        Channels = channels;
        var presets = FirmwareCodec.AllowedEffects(firmwareVersion, hasPerKeyHid: true)
            .Select(e => new FirmwarePreset(FirmwareCodec.PresetId(e.Code), e.Name)).ToArray();
        string? active = lighting.HasNativePreset && FirmwareCodec.IsAllowed(lighting.EffectCode, firmwareVersion, true) && lighting.EffectCode != FirmwareCodec.CustomFrameCode
            ? FirmwareCodec.PresetId(lighting.EffectCode) : null;
        _state = new FirmwareState(true, lighting.Valid, true, active, presets);
        _capabilities = new HardwareCapabilityReport(HwCapability.PerKey, true, lighting.Valid, true, true);
    }

    public TongfangChannels Channels { get; }
    public byte FirmwareVersion => _firmwareVersion;
    public FirmwareLightingReadback InitialLighting => _initialLighting;
    public HardwareCapabilityReport Capabilities => _capabilities;
    public FirmwareState State => _state;
    public bool SoftwareStreaming => _software;

    public static bool TryCreate(IHidChannel channel, TongfangChannels channels, out TongfangKeyboard? keyboard, out string failure)
    {
        keyboard = null;
        failure = "";
        if (!channel.IsOpen && !channel.Open())
        {
            failure = $"无法打开键盘 HID 接口（Win32 {channel.LastError}）";
            return false;
        }
        byte version = 0;
        bool verified = false;
        string lastResponse = "(无响应)";
        for (int attempt = 0; attempt < 3 && !verified; attempt++)
        {
            if (!channel.SetFeature(FirmwareCodec.HandshakeRequest()))
            {
                failure = "固件握手请求写入失败（Feature Report 被拒绝）";
                return false;
            }
            Thread.Sleep(1);
            var response = new byte[TongfangIds.FeatureReportLength];
            if (channel.GetFeature(response))
            {
                lastResponse = Convert.ToHexString(response);
                verified = FirmwareCodec.TryParseHandshake(response, out version);
            }
            else
            {
                lastResponse = "(无响应)";
            }
            if (!verified) Thread.Sleep(20);
        }
        if (!verified)
        {
            failure = $"固件握手响应未通过验证（非兼容的 ITE 键盘协议）：{lastResponse}";
            return false;
        }
        if (!channel.SetFeature(FirmwareCodec.ReadLightingRequest()))
        {
            failure = "读取当前固件灯效失败（0x88 请求被拒绝）";
            return false;
        }
        Thread.Sleep(1);
        var lightingResponse = new byte[TongfangIds.FeatureReportLength];
        var lighting = channel.GetFeature(lightingResponse) ? FirmwareCodec.ParseLighting(lightingResponse) : FirmwareLightingReadback.Invalid;
        keyboard = new TongfangKeyboard(channel, channels, version, lighting);
        return true;
    }

    public bool BeginSoftwareStreaming()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_software) return true;
            RefreshFirmwareLightingLocked();
            if (!WriteAll(FirmwareCodec.BuildEnterSoftwareModeWrites())) return false;
            _software = true;
            return true;
        }
    }

    public bool WriteSoftwareFrame(ReadOnlySpan<byte> frame512)
    {
        if (frame512.Length != TongfangIds.FrameSize) return false;
        lock (_gate)
        {
            if (_disposed || !_software) return false;
            if (!_channel.SetFeature(_frameFeature)) return false;
            for (int i = 0; i < 8; i++)
            {
                TongfangFrameTransmit.SplitChunk(frame512, i, _report);
                if (!_channel.Write(_report)) return false;
            }
            return true;
        }
    }

    public void StopSoftwareStreaming()
    {
        HandBackToFirmware();
    }

    public bool RefreshFirmwareLighting()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            return RefreshFirmwareLightingLocked();
        }
    }

    private bool RefreshFirmwareLightingLocked()
    {
        if (!_channel.SetFeature(FirmwareCodec.ReadLightingRequest())) return false;
        Thread.Sleep(1);
        var response = new byte[TongfangIds.FeatureReportLength];
        if (!_channel.GetFeature(response)) return false;
        var parsed = FirmwareCodec.ParseLighting(response);
        if (!parsed.Valid) return false;
        _lighting = parsed;
        _state = _state with
        {
            CanRead = true,
            ActivePreset = parsed.HasNativePreset && FirmwareCodec.Find(parsed.EffectCode) != null
                ? FirmwareCodec.PresetId(parsed.EffectCode) : null,
        };
        return true;
    }

    public bool SwitchPreset(string presetId, bool persist)
    {
        if (!FirmwareCodec.TryParsePresetId(presetId, out int code)) return false;
        if (code == FirmwareCodec.CustomFrameCode || !FirmwareCodec.IsAllowed(code, _firmwareVersion, true)) return false;
        lock (_gate)
        {
            if (_disposed) return false;
            _software = false;
            if (!WriteAll(BuildPresetWrites(code, persist))) return false;
            _state = _state with { ActivePreset = FirmwareCodec.PresetId(code) };
            return true;
        }
    }

    public bool SaveStaticFrame(ReadOnlySpan<byte> frame512, bool persist)
    {
        if (frame512.Length != TongfangIds.FrameSize) return false;
        var frame = frame512.ToArray();
        lock (_gate)
        {
            if (_disposed) return false;
            _software = false;
            if (!WriteAll(FirmwareCodec.BuildCustomFrameWrites(frame, Brightness(), persist))) return false;
            _state = _state with { ActivePreset = FirmwareCodec.PresetId(FirmwareCodec.CustomFrameCode) };
            return true;
        }
    }

    public bool HandBackToFirmware()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _software = false;
            return HandBackToFirmwareLocked();
        }
    }

    private bool HandBackToFirmwareLocked()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            bool written;
            if (_lighting.HasNativePreset && FirmwareCodec.Find(_lighting.EffectCode) != null)
            {
                written = WriteAll(FirmwareCodec.BuildPreservedWrites(_lighting, null, persist: false, _firmwareVersion));
                if (written) _state = _state with { ActivePreset = FirmwareCodec.PresetId(_lighting.EffectCode) };
            }
            else
            {
                int code = FallbackNativeEffect();
                written = WriteAll(FirmwareCodec.BuildEffectWrites(code, Brightness(), 5, 0, null, persist: false, _firmwareVersion));
                if (written) _state = _state with { ActivePreset = FirmwareCodec.PresetId(code) };
            }
            if (!written) continue;
            if (RefreshFirmwareLightingLocked() && _lighting.HasNativePreset) return true;
        }
        return false;
    }

    private int FallbackNativeEffect()
    {
        foreach (int code in new[] { 2, 1, 3 })
            if (FirmwareCodec.IsAllowed(code, _firmwareVersion, true)) return code;
        return 2;
    }

    public bool TransmitFirmwarePreset(int code, bool persist)
    {
        if (code == FirmwareCodec.CustomFrameCode || !FirmwareCodec.IsAllowed(code, _firmwareVersion, true)) return false;
        lock (_gate)
        {
            if (_disposed) return false;
            _software = false;
            if (!WriteAll(BuildPresetWrites(code, persist))) return false;
            _state = _state with { ActivePreset = FirmwareCodec.PresetId(code) };
            return true;
        }
    }

    private int Brightness() => _lighting.Valid && _lighting.Brightness > 0 ? Math.Clamp(_lighting.Brightness, 1, 100)
        : _initialLighting.Valid && _initialLighting.Brightness > 0 ? Math.Clamp(_initialLighting.Brightness, 1, 100) : 100;

    private List<HidWrite> BuildPresetWrites(int code, bool persist, int? brightness = null, int? speed = null, int? direction = null)
    {
        var def = FirmwareCodec.Find(code)!;
        int light = brightness ?? (_initialLighting.Valid && _initialLighting.Brightness > 0 ? Math.Clamp(_initialLighting.Brightness, 1, 100) : 100);
        int spd = speed ?? (_initialLighting.Valid ? Math.Clamp(_initialLighting.Speed, 1, 10) : 5);
        int dir = direction ?? FirmwareCodec.NormalizeDirection(def.Direction, _initialLighting.Valid ? _initialLighting.DirectionByte : 0);
        return FirmwareCodec.BuildEffectWrites(code, light, spd, dir, null, persist, _firmwareVersion);
    }

    private bool WriteAll(List<HidWrite> writes)
    {
        foreach (var item in writes)
        {
            bool ok = item.Output ? _channel.Write(item.Data) : _channel.SetFeature(item.Data);
            if (!ok) return false;
        }
        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _software = false;
            _disposed = true;
        }
        _channel.Dispose();
    }
}
