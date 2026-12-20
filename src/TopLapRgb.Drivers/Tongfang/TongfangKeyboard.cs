using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang.Hid;

namespace TopLapRgb.Drivers.Tongfang;

public sealed class TongfangKeyboard : IFirmwareController, IFirmwareFrameWriter, IDisposable
{
    private const int ReadbackFailureLimitBeforeBackoff = 2;
    private const long ReadbackBackoffInitialMs = 2000;
    private const long ReadbackBackoffMaxMs = 30000;
    private const int ReadbackBackoffMaxDoublings = 4;

    private readonly IHidChannel _channel;
    private readonly int _featureReportLength;
    private readonly int _outputReportLength;
    private readonly object _gate = new();
    private readonly Action<string>? _log;
    private readonly byte[] _frameFeature;
    private readonly byte[] _frameCommitFeature;
    private readonly byte[] _report;
    private readonly byte _firmwareVersion;
    private readonly FirmwareLightingReadback _initialLighting;
    private readonly HardwareCapabilityReport _capabilities;
    private FirmwareLightingReadback _lighting;
    private byte[]? _persistedCustomFrame;
    private int _persistedCustomBrightness;
    private volatile FirmwareState _state;
    private volatile bool _software;
    private bool _faulted;
    private bool _disposed;
    private int _readbackFailureCount;
    private long _readbackPausedUntil;

    private TongfangKeyboard(IHidChannel channel, TongfangChannels channels, byte firmwareVersion, FirmwareLightingReadback lighting,
        Action<string>? log = null)
    {
        _channel = channel;
        _featureReportLength = channel.Descriptor.FeatureReportLength;
        _outputReportLength = channel.Descriptor.OutputReportLength;
        _log = log;
        _firmwareVersion = firmwareVersion;
        _initialLighting = lighting;
        _lighting = lighting;
        _frameFeature = FirmwareCodec.FrameFeature(_featureReportLength);
        _frameCommitFeature = FirmwareCodec.EffectFrame(FirmwareCodec.CustomFrameCode, 100, 0, 0, false, _featureReportLength);
        _report = new byte[_outputReportLength];
        Channels = channels;
        var presets = FirmwareCodec.AllowedEffects(firmwareVersion, hasPerKeyHid: true)
            .Select(e => new FirmwarePreset(FirmwareCodec.PresetId(e.Code), e.Name, e.Code == FirmwareCodec.CustomFrameCode)).ToArray();
        string? active = IsRetainedNativePreset(lighting) ? FirmwareCodec.PresetId(lighting.EffectCode) : null;
        _state = new FirmwareState(true, lighting.Valid, true, active, presets);
        _capabilities = new HardwareCapabilityReport(HwCapability.PerKey, true, lighting.Valid, true, true);
    }

    public TongfangChannels Channels { get; }
    public byte FirmwareVersion => _firmwareVersion;
    public FirmwareLightingReadback InitialLighting => _initialLighting;
    public HardwareCapabilityReport Capabilities => _capabilities;
    public FirmwareState State => _state;
    public bool SoftwareStreaming => _software;
    /// <summary>任一 HID 写入失败或超时后置位，之后拒绝一切写入，避免继续冲击已无响应的控制器。</summary>
    public bool Faulted => _faulted;
    /// <summary>底层通道已进入永久墓碑状态，当前实例不可再用，只能重建。</summary>
    public bool IsChannelAbandoned => _channel is IHidChannelHealth { IsAbandoned: true };

    private bool EnsureWritableLocked()
    {
        if (_disposed) return false;
        if (IsChannelAbandoned)
        {
            FaultLocked();
            return false;
        }
        return !_faulted;
    }

    public static bool TryCreate(IHidChannel channel, TongfangChannels channels, out TongfangKeyboard? keyboard, out string failure,
        Action<string>? log = null)
    {
        keyboard = null;
        failure = "";
        int featureReportLength = channel.Descriptor.FeatureReportLength;
        if (!TongfangIds.IsSupportedFeatureReportLength(featureReportLength))
        {
            failure = $"Feature 报告长度 {featureReportLength} 字节不受支持（需 {TongfangIds.MinFeatureReportLength}–{TongfangIds.MaxFeatureReportLength} 字节）";
            return false;
        }
        int outputReportLength = channel.Descriptor.OutputReportLength;
        if (!TongfangIds.IsSupportedOutputReportLength(outputReportLength))
        {
            failure = $"Output 报告长度 {outputReportLength} 字节不受支持（至少 {TongfangIds.MinOutputReportLength} 字节）";
            return false;
        }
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
            if (!channel.SetFeature(FirmwareCodec.HandshakeRequest(featureReportLength)))
            {
                failure = $"固件握手请求写入失败（Feature Report 被拒绝 Win32 {channel.LastError}）";
                return false;
            }
            Thread.Sleep(1);
            var response = new byte[featureReportLength];
            if (channel.GetFeature(response))
            {
                lastResponse = Convert.ToHexString(response);
                verified = FirmwareCodec.TryParseHandshake(response, out version);
            }
            else
            {
                lastResponse = $"(无响应 Win32 {channel.LastError})";
            }
            if (!verified) Thread.Sleep(20);
        }
        if (!verified)
        {
            failure = $"固件握手响应未通过验证（非兼容的 ITE 键盘协议）：{lastResponse}";
            return false;
        }
        if (!channel.SetFeature(FirmwareCodec.ReadLightingRequest(featureReportLength)))
        {
            failure = "读取当前固件灯效失败（0x88 请求被拒绝）";
            return false;
        }
        Thread.Sleep(1);
        var lightingResponse = new byte[featureReportLength];
        var lighting = channel.GetFeature(lightingResponse) ? FirmwareCodec.ParseLighting(lightingResponse) : FirmwareLightingReadback.Invalid;
        keyboard = new TongfangKeyboard(channel, channels, version, lighting, log);
        return true;
    }

    /// <summary>仅供强杀自愈使用：跳过握手/当前回读，直接以标记的初始回读构造可交还实例。</summary>
    internal static TongfangKeyboard CreateForRecovery(IHidChannel channel, TongfangChannels channels,
        byte firmwareVersion, FirmwareLightingReadback lighting, Action<string>? log = null) => new(channel, channels, firmwareVersion, lighting, log);

    public bool BeginSoftwareStreaming()
    {
        lock (_gate)
        {
            if (!EnsureWritableLocked()) return false;
            if (_software) return true;
            if (!RefreshFirmwareLightingLocked()) return false;
            // 进入软件流前先原子写标记；失败则 fail-closed，不进入软件流，异常不进入渲染路径。
            if (!TongfangModeMarker.MarkEnteringSoftware(_channel, _firmwareVersion, _lighting)) return false;
            if (!WriteAll(FirmwareCodec.BuildEnterSoftwareModeWrites(_featureReportLength, _outputReportLength), out int applied))
            {
                // 未发出任何进入写才确认设备仍在固件模式；半途失败状态不确定，保留标记供自愈幂等交还。
                if (applied == 0) TongfangModeMarker.Clear();
                return false;
            }
            _software = true;
            return true;
        }
    }

    /// <summary>固件热键接管后重新进入软件流：重写进入序列把设备拉回自定义帧模式。</summary>
    public bool ReenterSoftwareStreaming()
    {
        lock (_gate)
        {
            if (!EnsureWritableLocked()) return false;
            if (!_software) return BeginSoftwareStreaming();
            return WriteAll(FirmwareCodec.BuildEnterSoftwareModeWrites(_featureReportLength, _outputReportLength));
        }
    }

    public bool WriteSoftwareFrame(ReadOnlySpan<byte> frame512)
    {
        if (frame512.Length != TongfangIds.FrameSize) return false;
        lock (_gate)
        {
            if (_disposed || !EnsureWritableLocked() || !_software) return false;
            if (!_channel.SetFeature(_frameFeature))
            {
                FaultLocked();
                return false;
            }
            int chunkCount = TongfangFrameTransmit.GetChunkCount(_outputReportLength);
            for (int i = 0; i < chunkCount; i++)
            {
                TongfangFrameTransmit.SplitChunk(frame512, i, _report, _outputReportLength);
                if (!_channel.Write(_report))
                {
                    FaultLocked();
                    return false;
                }
            }
            if (!_channel.SetFeature(_frameCommitFeature))
            {
                FaultLocked();
                return false;
            }
            return true;
        }
    }

    private void FaultLocked()
    {
        _faulted = true;
        _software = false;
    }

    public void StopSoftwareStreaming()
    {
        HandBackToFirmware();
    }

    public bool RefreshFirmwareLighting()
    {
        lock (_gate)
        {
            if (_disposed || !EnsureWritableLocked()) return false;
            return RefreshFirmwareLightingLocked();
        }
    }

    private bool RefreshFirmwareLightingLocked()
    {
        if (_faulted) return false;
        if (IsChannelAbandoned)
        {
            FaultLocked();
            return false;
        }
        long now = Environment.TickCount64;
        if (_readbackFailureCount > ReadbackFailureLimitBeforeBackoff && now < _readbackPausedUntil) return false;
        if (!_channel.SetFeature(FirmwareCodec.ReadLightingRequest(_featureReportLength)))
        {
            FaultLocked();
            return false;
        }
        Thread.Sleep(1);
        var response = new byte[_featureReportLength];
        if (!_channel.GetFeature(response))
        {
            FaultLocked();
            return false;
        }
        var parsed = FirmwareCodec.ParseLighting(response);
        if (!parsed.Valid)
        {
            _readbackFailureCount++;
            if (_readbackFailureCount > ReadbackFailureLimitBeforeBackoff)
            {
                int doublings = Math.Min(_readbackFailureCount - (ReadbackFailureLimitBeforeBackoff + 1), ReadbackBackoffMaxDoublings);
                long delay = Math.Min(ReadbackBackoffInitialMs << doublings, ReadbackBackoffMaxMs);
                _readbackPausedUntil = now + delay;
            }
            return false;
        }
        _readbackFailureCount = 0;
        _readbackPausedUntil = 0;
        _lighting = parsed;
        // 回读仅供模式标记使用，不改写显式固件操作维护的 ActivePreset。
        _state = _state with { CanRead = true };
        return true;
    }

    public bool SwitchPreset(string presetId, bool persist)
    {
        if (!FirmwareCodec.TryParsePresetId(presetId, out int code)) return false;
        if (code == FirmwareCodec.CustomFrameCode || !FirmwareCodec.IsAllowed(code, _firmwareVersion, true)) return false;
        lock (_gate)
        {
            if (_disposed || !EnsureWritableLocked()) return false;
            _software = false;
            if (!WriteAll(BuildPresetWrites(code, persist))) return false;
            TongfangModeMarker.Clear();
            if (persist)
            {
                _persistedCustomFrame = null;
                _persistedCustomBrightness = 0;
            }
            MarkNativePresetReadbackLocked(code);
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
            if (_disposed || !EnsureWritableLocked()) return false;
            int brightness = Brightness();
            _software = false;
            if (!WriteAll(FirmwareCodec.BuildCustomFrameWrites(frame, brightness, persist, _featureReportLength, _outputReportLength))) return false;
            TongfangModeMarker.Clear();
            if (persist)
            {
                _persistedCustomFrame = frame;
                _persistedCustomBrightness = brightness;
            }
            byte brightnessByte = FirmwareCodec.BrightnessByte(brightness);
            _lighting = new FirmwareLightingReadback(true, 2, FirmwareCodec.CustomFrameCode, 0, brightness, 0, 0, brightnessByte);
            _state = _state with { ActivePreset = FirmwareCodec.PresetId(FirmwareCodec.CustomFrameCode) };
            return true;
        }
    }

    private void MarkNativePresetReadbackLocked(int code)
    {
        var def = FirmwareCodec.Find(code);
        if (def == null) return;
        int brightness = _initialLighting.Valid && _initialLighting.Brightness > 0 ? Math.Clamp(_initialLighting.Brightness, 1, 100) : 100;
        int speed = _initialLighting.Valid ? Math.Clamp(_initialLighting.Speed, 1, 10) : 5;
        int direction = FirmwareCodec.NormalizeDirection(def.Direction, _initialLighting.Valid ? _initialLighting.DirectionByte : 0);
        byte speedByte = FirmwareCodec.SpeedByte(speed);
        byte brightnessByte = FirmwareCodec.BrightnessByte(brightness);
        _lighting = new FirmwareLightingReadback(true, 2, code,
            FirmwareCodec.SpeedFromByte(speedByte), FirmwareCodec.BrightnessFromByte(brightnessByte),
            direction, speedByte, brightnessByte);
    }

    public bool HandBackToFirmware()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _software = false;
            if (_faulted) return false;
            if (IsChannelAbandoned)
            {
                FaultLocked();
                return false;
            }
            bool ok = HandBackToFirmwareLocked();
            if (ok) TongfangModeMarker.Clear();
            return ok;
        }
    }

    private bool HandBackToFirmwareLocked()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (_faulted) return false;
            if (IsRetainedNativePreset(_lighting))
            {
                bool written = WriteAll(FirmwareCodec.BuildPreservedWrites(_lighting, null, persist: false, _firmwareVersion, _featureReportLength, _outputReportLength));
                if (written) _state = _state with { ActivePreset = FirmwareCodec.PresetId(_lighting.EffectCode) };
                if (!written) continue;
                if (RefreshFirmwareLightingLocked() && IsRetainedNativePreset(_lighting)) return true;
                continue;
            }
            if (_persistedCustomFrame != null && IsCustomFrame(_lighting))
            {
                bool replayed = WriteAll(FirmwareCodec.BuildCustomFrameWrites(_persistedCustomFrame, _persistedCustomBrightness, persist: false, _featureReportLength, _outputReportLength));
                if (replayed && RefreshFirmwareLightingLocked() && IsCustomFrame(_lighting))
                {
                    _state = _state with { ActivePreset = FirmwareCodec.PresetId(FirmwareCodec.CustomFrameCode) };
                    return true;
                }
                _log?.Invoke(replayed
                    ? "交还固件：持久化自定义画面回读校验未通过，回退默认固件灯效"
                    : "交还固件：持久化自定义画面写入失败，回退默认固件灯效");
                if (_faulted) return false;
            }
            int code = FallbackNativeEffect();
            bool fallbackWritten = WriteAll(FirmwareCodec.BuildEffectWrites(code, Brightness(), 5, 0, null, persist: false, _firmwareVersion, _featureReportLength, _outputReportLength));
            if (fallbackWritten) _state = _state with { ActivePreset = FirmwareCodec.PresetId(code) };
            if (!fallbackWritten) continue;
            if (RefreshFirmwareLightingLocked() && IsRetainedNativePreset(_lighting)) return true;
        }
        return false;
    }

    private static bool IsCustomFrame(FirmwareLightingReadback lighting) =>
        lighting.Valid && lighting.ModeKind == 2 && lighting.EffectCode == FirmwareCodec.CustomFrameCode;

    /// <summary>退出/自愈兜底：只写出固件帧，不依赖回读验证，返回是否已写出。</summary>
    public bool HandBackBestEffort()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _software = false;
            if (IsChannelAbandoned)
            {
                FaultLocked();
                return false;
            }
            List<HidWrite> writes;
            if (IsRetainedNativePreset(_lighting))
                writes = FirmwareCodec.BuildPreservedWrites(_lighting, null, persist: false, _firmwareVersion, _featureReportLength, _outputReportLength);
            else if (_persistedCustomFrame != null && IsCustomFrame(_lighting))
                writes = FirmwareCodec.BuildCustomFrameWrites(_persistedCustomFrame, _persistedCustomBrightness, persist: false, _featureReportLength, _outputReportLength);
            else
                writes = FirmwareCodec.BuildEffectWrites(FallbackNativeEffect(), Brightness(), 5, 0, null, persist: false, _firmwareVersion, _featureReportLength, _outputReportLength);
            if (!WriteAll(writes, ignoreFault: true)) return false;
            TongfangModeMarker.Clear();
            return true;
        }
    }

    private bool IsRetainedNativePreset(FirmwareLightingReadback lighting) =>
        lighting.HasNativePreset && FirmwareCodec.IsAllowed(lighting.EffectCode, _firmwareVersion, true);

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
            if (_disposed || !EnsureWritableLocked()) return false;
            _software = false;
            if (!WriteAll(BuildPresetWrites(code, persist))) return false;
            TongfangModeMarker.Clear();
            if (persist)
            {
                _persistedCustomFrame = null;
                _persistedCustomBrightness = 0;
            }
            MarkNativePresetReadbackLocked(code);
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
        return FirmwareCodec.BuildEffectWrites(code, light, spd, dir, null, persist, _firmwareVersion, _featureReportLength, _outputReportLength);
    }

    private bool WriteAll(List<HidWrite> writes, bool ignoreFault = false) =>
        WriteAll(writes, out _, ignoreFault);

    private bool WriteAll(List<HidWrite> writes, out int applied, bool ignoreFault = false)
    {
        applied = 0;
        if (_faulted && !ignoreFault) return false;
        if (IsChannelAbandoned)
        {
            FaultLocked();
            return false;
        }
        foreach (var item in writes)
        {
            bool ok = item.Output ? _channel.Write(item.Data) : _channel.SetFeature(item.Data);
            if (!ok)
            {
                FaultLocked();
                return false;
            }
            applied++;
        }
        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _software = false;
            _persistedCustomFrame = null;
            _persistedCustomBrightness = 0;
            _disposed = true;
        }
        _channel.Dispose();
    }
}
