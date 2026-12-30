using TopLapRgb.Core;
using TopLapRgb.Platform.Windows.Hid;

namespace TopLapRgb.Drivers.Tongfang;

public sealed class TongfangKeyboard : IFirmwareController, IFirmwareFrameWriter, IDeviceIdleControl, IDisposable
{
    private const int ReadbackFailureLimitBeforeBackoff = 2;
    private const long ReadbackBackoffInitialMs = 2000;
    private const long ReadbackBackoffMaxMs = 30000;
    private const int ReadbackBackoffMaxDoublings = 4;
    private const long ProbeIntervalMs = 1000;
    private const long ReconnectMinDelayMs = 1000;
    private const long ReconnectMaxDelayMs = 10_000;
    private const int DefaultFirmwareSpeed = 5;
    private const int DefaultFirmwareDirection = 0;
    private const int MaxPaletteColors = 7;

    private readonly IHidChannel _channel;
    private readonly TongfangHidActor _actor;
    private readonly int _featureReportLength;
    private readonly int _outputReportLength;
    private readonly object _gate = new();
    private readonly Action<string>? _log;
    private readonly byte[] _readRequest;
    private readonly byte[] _readbackResponse;
    private readonly byte[] _pendingFrame;
    private readonly byte _firmwareVersion;
    private readonly FirmwareLightingReadback _initialLighting;
    private readonly HardwareCapabilityReport _capabilities;
    private FirmwareLightingReadback _lighting;
    private IReadOnlyList<RgbColor>? _colors;
    private byte[]? _persistedCustomFrame;
    private int _persistedCustomBrightness;
    private volatile FirmwareState _state;
    private volatile bool _software;
    private volatile DeviceControlState _controlState;
    private EffectReadback _lastReadback;
    private bool _faulted;
    private bool _disposed;
    private int _readbackFailureCount;
    private long _readbackPausedUntil;
    private PowerObservationWindow _powerWindow;
    private long _lastProbeAtMs;
    private long _reconnectAt;
    private long _reconnectDelayMs = ReconnectMinDelayMs;
    private bool _forceFullFrame;
    private long _lastBeginFailLogMs;
    private bool _idleWasSoftware;
    private int _idleBrightness;
    private FirmwareLightingReadback _idleLighting;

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
        _readRequest = FirmwareCodec.ReadLightingRequest(_featureReportLength);
        _readbackResponse = new byte[_featureReportLength];
        _pendingFrame = new byte[TongfangIds.FrameSize];
        _actor = new TongfangHidActor(channel, _featureReportLength, _outputReportLength);
        Channels = channels;
        var presets = FirmwareCodec.AllowedEffects(firmwareVersion, hasPerKeyHid: true)
            .Select(e => new FirmwarePreset(FirmwareCodec.PresetId(e.Code), e.Name, e.Code == FirmwareCodec.CustomFrameCode,
                e.Color, e.EditableColor, e.HasSpeed, e.Direction, e.NameEn)).ToArray();
        string? active = IsRetainedNativePreset(lighting) ? FirmwareCodec.PresetId(lighting.EffectCode) : null;
        _state = SyncCurrentParamsLocked(new FirmwareState(true, lighting.Valid, true, active, presets));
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
    internal DeviceControlState ControlState => _controlState;
    public bool IsIdleSleeping => _controlState == DeviceControlState.IdleSleeping;
    public bool OutcomeUnknown => _controlState == DeviceControlState.OutcomeUnknown;

    internal EffectReadback LastReadback
    {
        get
        {
            lock (_gate) return _lastReadback;
        }
    }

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
            if (!EnsureWritableLocked())
            {
                LogBeginFail("通道不可写");
                return false;
            }
            if (_software) return true;
            // 0x88 回读仅用于取交还基线；格式不符时保留既有基线继续进入软件流。
            // 回读通信失败会置位 _faulted，由下方写入门禁继续 fail-closed。
            _ = RefreshFirmwareLightingLocked();
            if (!EnsureWritableLocked())
            {
                LogBeginFail("0x88 回读通信失败");
                return false;
            }
            // 进入软件流前先原子写标记；失败则 fail-closed，不进入软件流，异常不进入渲染路径。
            if (!TongfangModeMarker.MarkEnteringSoftware(_channel, _firmwareVersion, _lighting))
            {
                LogBeginFail("状态标记写入失败");
                return false;
            }
            if (!WriteAll(FirmwareCodec.BuildEnterSoftwareModeWrites(_featureReportLength, _outputReportLength), out int applied))
            {
                // 未发出任何进入写才确认设备仍在固件模式；半途失败状态不确定，保留标记供自愈幂等交还。
                if (applied == 0) TongfangModeMarker.Clear();
                LogBeginFail("进入序列写入失败（已应用 " + applied + " 条）");
                return false;
            }
            _lastBeginFailLogMs = 0;
            _software = true;
            _controlState = DeviceControlState.SoftwareActive;
            _forceFullFrame = true;
            return true;
        }
    }

    private void LogBeginFail(string reason)
    {
        if (_log == null) return;
        long now = Environment.TickCount64;
        if (_lastBeginFailLogMs != 0 && now - _lastBeginFailLogMs < 10_000) return;
        _lastBeginFailLogMs = now;
        _log("进入软件流失败：" + reason);
    }

    /// <summary>固件热键接管后重新进入软件流：重写进入序列把设备拉回自定义帧模式。</summary>
    public bool ReenterSoftwareStreaming()
    {
        lock (_gate)
        {
            if (!EnsureWritableLocked()) return false;
            if (!_software) return BeginSoftwareStreaming();
            if (!WriteAll(FirmwareCodec.BuildEnterSoftwareModeWrites(_featureReportLength, _outputReportLength))) return false;
            _controlState = DeviceControlState.SoftwareActive;
            _forceFullFrame = true;
            return true;
        }
    }

    public bool WriteSoftwareFrame(ReadOnlySpan<byte> frame512)
    {
        if (frame512.Length != TongfangIds.FrameSize) return false;
        lock (_gate)
        {
            if (_disposed || !EnsureWritableLocked() || !_software) return false;
            frame512.CopyTo(_pendingFrame);
            if (!_actor.WriteFrame(_pendingFrame, _forceFullFrame, out _))
            {
                NoteWriteFailureLocked();
                return false;
            }
            _forceFullFrame = false;
            if (_controlState != DeviceControlState.RecoveryPending) _controlState = DeviceControlState.SoftwareActive;
            return true;
        }
    }

    private void FaultLocked()
    {
        _faulted = true;
        _software = false;
        EnterDisconnectedLocked();
    }

    private void EnterDisconnectedLocked()
    {
        _controlState = DeviceControlState.Disconnected;
        if (IsChannelAbandoned)
        {
            _reconnectAt = long.MaxValue;
            return;
        }
        long now = Environment.TickCount64;
        _reconnectAt = now + _reconnectDelayMs;
        _reconnectDelayMs = Math.Min(_reconnectDelayMs * 2, ReconnectMaxDelayMs);
        if (!_disposed) _actor.CloseHandle();
    }

    private void EscalateUnknownLocked()
    {
        _faulted = true;
        _software = false;
        if (_controlState != DeviceControlState.Disconnected) _controlState = DeviceControlState.OutcomeUnknown;
    }

    /// <summary>写入/回滚失败后的 0x88 权威回读：结果与预期相符则同步真实状态，否则锁定 OutcomeUnknown 禁止盲重试。</summary>
    private void NoteWriteFailureLocked()
    {
        _faulted = true;
        _software = false;
        if (IsChannelAbandoned)
        {
            _controlState = DeviceControlState.Disconnected;
            _reconnectAt = long.MaxValue;
            return;
        }
        if (!TryReadEffectLocked(out var readback))
        {
            _controlState = DeviceControlState.OutcomeUnknown;
            return;
        }
        _lastReadback = readback;
        if (readback.IsSoftwareMarker)
        {
            _faulted = false;
            _software = true;
            _controlState = DeviceControlState.SoftwareActive;
        }
        else if (readback.IsExternalEffect) _controlState = DeviceControlState.FirmwareActive;
        else _controlState = DeviceControlState.OutcomeUnknown;
    }

    private bool TryReadEffectLocked(out EffectReadback readback)
    {
        readback = default;
        if (!_actor.SetFeature(_readRequest)) return false;
        // 等待设备处理 0x88 请求的 1ms 间隔待真机验证。
        Thread.Sleep(1);
        Array.Clear(_readbackResponse);
        if (!_actor.GetFeature(_readbackResponse)) return false;
        return FirmwareCodec.TryParseEffectReadback(_readbackResponse, out readback);
    }

    // 0x88 亮度字节沿用 BrightnessByte(0..50) 编码，按 ×2 解码为 0..100；待真机确认软件态读数。
    private static int DecodeBrightness(byte raw) => FirmwareCodec.BrightnessFromByte(raw);

    /// <summary>软件态读回 0x33 + 0x00/0xF0 时采纳硬件亮度；外部灯效读回则让权；AC 观察窗内 0 亮度视为抖动。</summary>
    private DeviceProbeResult ObserveReadbackLocked(EffectReadback readback, long now, out int brightnessPercent)
    {
        brightnessPercent = -1;
        _lastReadback = readback;
        if (!_software && _controlState != DeviceControlState.SoftwareActive) return DeviceProbeResult.Unchanged;
        if (readback.IsSoftwareMarker)
        {
            // 0xF0 在 X6 主板固件上的全部触发条件待真机验证，目前仅按双标记之一采纳。
            if (readback.Brightness > 100) return DeviceProbeResult.Unchanged;
            if (readback.Brightness == 0 && now < _powerWindow.SettlingUntil) return DeviceProbeResult.JitterIgnored;
            brightnessPercent = DecodeBrightness(readback.Brightness);
            return DeviceProbeResult.BrightnessAdopted;
        }
        if (readback.IsExternalEffect)
        {
            _software = false;
            _controlState = DeviceControlState.FirmwareActive;
            return DeviceProbeResult.YieldedToFirmware;
        }
        return DeviceProbeResult.Unchanged;
    }

    internal DeviceProbeResult PollReadback(out int brightnessPercent)
    {
        lock (_gate) return PollReadbackLocked(Environment.TickCount64, out brightnessPercent);
    }

    private DeviceProbeResult PollReadbackLocked(long now, out int brightnessPercent)
    {
        brightnessPercent = -1;
        if (_disposed) return DeviceProbeResult.Unchanged;
        if (_controlState == DeviceControlState.Disconnected) return DeviceProbeResult.Disconnected;
        if (_controlState == DeviceControlState.OutcomeUnknown) return DeviceProbeResult.OutcomeUnknown;
        if (_controlState == DeviceControlState.IdleSleeping) return DeviceProbeResult.OffConfirmed;
        if (_faulted)
        {
            FaultLocked();
            return DeviceProbeResult.Disconnected;
        }
        if (IsChannelAbandoned)
        {
            FaultLocked();
            return DeviceProbeResult.Disconnected;
        }
        if (!TryReadEffectLocked(out var readback))
        {
            FaultLocked();
            return DeviceProbeResult.Disconnected;
        }
        return ObserveReadbackLocked(readback, now, out brightnessPercent);
    }

    internal DeviceProbeResult Reconcile(out int brightnessPercent)
    {
        lock (_gate) return ReconcileLocked(Environment.TickCount64, out brightnessPercent);
    }

    private DeviceProbeResult ReconcileLocked(long now, out int brightnessPercent)
    {
        brightnessPercent = -1;
        if (_disposed) return DeviceProbeResult.Unchanged;
        if (_controlState == DeviceControlState.Disconnected)
        {
            if (IsChannelAbandoned || now < _reconnectAt) return DeviceProbeResult.Disconnected;
            if (!_actor.Open())
            {
                EnterDisconnectedLocked();
                return DeviceProbeResult.Disconnected;
            }
            _reconnectDelayMs = ReconnectMinDelayMs;
            _reconnectAt = 0;
            _faulted = false;
            _forceFullFrame = true;
        }
        else if (IsChannelAbandoned)
        {
            FaultLocked();
            return DeviceProbeResult.Disconnected;
        }
        if (!TryReadEffectLocked(out var readback))
        {
            if (_controlState == DeviceControlState.OutcomeUnknown) return DeviceProbeResult.OutcomeUnknown;
            FaultLocked();
            return DeviceProbeResult.Disconnected;
        }
        _lastReadback = readback;
        if (readback.IsSoftwareMarker)
        {
            _faulted = false;
            _software = true;
            _forceFullFrame = true;
            _controlState = DeviceControlState.SoftwareActive;
            return ObserveReadbackLocked(readback, now, out brightnessPercent);
        }
        _software = false;
        _faulted = false;
        _forceFullFrame = true;
        if (readback.IsExternalEffect)
        {
            _controlState = DeviceControlState.FirmwareActive;
            return DeviceProbeResult.YieldedToFirmware;
        }
        if (readback.IsOff)
        {
            _controlState = DeviceControlState.Idle;
            return DeviceProbeResult.Unchanged;
        }
        _controlState = DeviceControlState.OutcomeUnknown;
        return DeviceProbeResult.OutcomeUnknown;
    }

    /// <summary>宿主轮询入口：驱动内部按 1s 回读、电源边沿后 1.5s/3s 对账自行决定是否访问 HID。</summary>
    public DeviceMaintenanceResult Maintain(out int brightnessPercent)
    {
        brightnessPercent = -1;
        lock (_gate)
        {
            if (_disposed) return DeviceMaintenanceResult.Ok;
            long now = Environment.TickCount64;
            if (_powerWindow.TryTakeDue(now))
                return ToMaintenance(ReconcileLocked(now, out int reconciled), reconciled, out brightnessPercent);
            if (_lastProbeAtMs != 0 && now - _lastProbeAtMs < ProbeIntervalMs) return DeviceMaintenanceResult.Ok;
            _lastProbeAtMs = now;
            if (_controlState == DeviceControlState.Disconnected)
                return ToMaintenance(ReconcileLocked(now, out int reconciled), reconciled, out brightnessPercent);
            if (_controlState != DeviceControlState.SoftwareActive) return DeviceMaintenanceResult.Ok;
            return ToMaintenance(PollReadbackLocked(now, out int polled), polled, out brightnessPercent);
        }
    }

    private static DeviceMaintenanceResult ToMaintenance(DeviceProbeResult result, int sourcePercent, out int brightnessPercent)
    {
        brightnessPercent = -1;
        switch (result)
        {
            case DeviceProbeResult.BrightnessAdopted:
                brightnessPercent = sourcePercent;
                return DeviceMaintenanceResult.BrightnessChanged;
            case DeviceProbeResult.YieldedToFirmware:
                return DeviceMaintenanceResult.ExternalControlDetected;
            case DeviceProbeResult.Disconnected:
                return DeviceMaintenanceResult.Disconnected;
            case DeviceProbeResult.OutcomeUnknown:
                return DeviceMaintenanceResult.OutcomeUnknown;
            default:
                return DeviceMaintenanceResult.Ok;
        }
    }

    public void NotifyPowerSourceChanged()
    {
        lock (_gate)
        {
            if (_disposed) return;
            long now = Environment.TickCount64;
            _powerWindow.Open(now);
            _forceFullFrame = true;
            if (_controlState == DeviceControlState.SoftwareActive) _controlState = DeviceControlState.RecoveryPending;
        }
    }

    public bool TryEnterIdleSleep()
    {
        lock (_gate)
        {
            if (_disposed || _faulted) return false;
            if (_controlState is not (DeviceControlState.SoftwareActive or DeviceControlState.FirmwareActive)) return false;
            if (IsChannelAbandoned)
            {
                FaultLocked();
                return false;
            }
            bool wasSoftware = _software && _controlState == DeviceControlState.SoftwareActive;
            var beforeLighting = _lighting;
            int brightness = Brightness();
            if (!_actor.SetFeature(FirmwareCodec.TurnOffFeature(_featureReportLength)))
            {
                NoteWriteFailureLocked();
                return false;
            }
            bool confirmed = TryReadEffectLocked(out var readback)
                && (wasSoftware ? readback.IsSoftwareOffMarker : readback.IsOff);
            if (!confirmed)
            {
                RollBackIdleLocked(wasSoftware, beforeLighting, brightness);
                return false;
            }
            _idleWasSoftware = wasSoftware;
            _idleLighting = beforeLighting;
            _idleBrightness = brightness;
            _lastReadback = readback;
            _software = false;
            _controlState = DeviceControlState.IdleSleeping;
            return true;
        }
    }

    private void RollBackIdleLocked(bool wasSoftware, FirmwareLightingReadback beforeLighting, int brightness)
    {
        if (wasSoftware)
        {
            if (WriteAll(FirmwareCodec.BuildEnterSoftwareModeWrites(_featureReportLength, _outputReportLength))
                && TryReadEffectLocked(out var rb) && rb.IsSoftwareMarker)
            {
                _software = true;
                _controlState = DeviceControlState.SoftwareActive;
                _forceFullFrame = true;
                return;
            }
        }
        else
        {
            // 保留路径沿用已缓存配色；兜底灯效能力未知，速度/方向/配色均回到固件默认值。
            var writes = IsRetainedNativePreset(beforeLighting)
                ? FirmwareCodec.BuildPreservedWrites(beforeLighting, ColorsForEffect(beforeLighting.EffectCode), persist: false, _firmwareVersion, _featureReportLength, _outputReportLength)
                : FirmwareCodec.BuildEffectWrites(FallbackNativeEffect(), brightness, DefaultFirmwareSpeed, DefaultFirmwareDirection, null, persist: false, _firmwareVersion, _featureReportLength, _outputReportLength);
            if (WriteAll(writes) && TryReadEffectLocked(out var rb) && rb.IsExternalEffect)
            {
                _software = false;
                _controlState = DeviceControlState.FirmwareActive;
                _forceFullFrame = true;
                return;
            }
        }
        EscalateUnknownLocked();
    }

    public bool ExitIdleSleep()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_controlState != DeviceControlState.IdleSleeping) return false;
            if (IsChannelAbandoned)
            {
                FaultLocked();
                return false;
            }
            if (_idleWasSoftware)
            {
                if (!WriteAll(FirmwareCodec.BuildEnterSoftwareModeWrites(_featureReportLength, _outputReportLength))
                    || !TryReadEffectLocked(out var rb) || !rb.IsSoftwareMarker)
                {
                    EscalateUnknownLocked();
                    return false;
                }
                _software = true;
                _controlState = DeviceControlState.SoftwareActive;
                _forceFullFrame = true;
                _lastReadback = rb;
                return true;
            }
            var lighting = _idleLighting;
            // 同 RollBackIdleLocked：保留路径还原缓存配色，兜底路径使用固件默认参数。
            var writes = IsRetainedNativePreset(lighting)
                ? FirmwareCodec.BuildPreservedWrites(lighting, ColorsForEffect(lighting.EffectCode), persist: false, _firmwareVersion, _featureReportLength, _outputReportLength)
                : FirmwareCodec.BuildEffectWrites(FallbackNativeEffect(), _idleBrightness, DefaultFirmwareSpeed, DefaultFirmwareDirection, null, persist: false, _firmwareVersion, _featureReportLength, _outputReportLength);
            if (!WriteAll(writes) || !TryReadEffectLocked(out var readback) || !readback.IsExternalEffect)
            {
                EscalateUnknownLocked();
                return false;
            }
            _software = false;
            _controlState = DeviceControlState.FirmwareActive;
            _forceFullFrame = true;
            _lastReadback = readback;
            return true;
        }
    }

    public void StopSoftwareStreaming()
    {
        lock (_gate) _software = false;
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
        if (!_actor.SetFeature(_readRequest))
        {
            FaultLocked();
            return false;
        }
        Thread.Sleep(1);
        Array.Clear(_readbackResponse);
        if (!_actor.GetFeature(_readbackResponse))
        {
            FaultLocked();
            return false;
        }
        var parsed = FirmwareCodec.ParseLighting(_readbackResponse);
        if (!parsed.Valid)
        {
            // 0x33 + 0x00/0xF0 为软件自定义帧（含熄灯标记），并非固件原生灯效；
            // 按回读亮度记入交还基线（HasNativePreset 排除 51），允许继续重建活跃软件帧。
            if (FirmwareCodec.TryParseEffectReadback(_readbackResponse, out var marker) && marker.IsSoftwareMarker)
            {
                _readbackFailureCount = 0;
                _readbackPausedUntil = 0;
                _lastReadback = marker;
                _lighting = new FirmwareLightingReadback(true, 2, FirmwareCodec.CustomFrameCode, DefaultFirmwareSpeed,
                    DecodeBrightness(marker.Brightness), 0, 0, marker.Brightness);
                _state = SyncCurrentParamsLocked(_state with { CanRead = true });
                return true;
            }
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
        _state = SyncCurrentParamsLocked(_state with { CanRead = true });
        return true;
    }

    public bool SwitchPreset(string presetId, bool persist) => ApplyPreset(presetId, null, persist);

    public bool ApplyPreset(string presetId, FirmwareEffectParams? options, bool persist)
    {
        if (!FirmwareCodec.TryParsePresetId(presetId, out int code)) return false;
        if (code == FirmwareCodec.CustomFrameCode || !FirmwareCodec.IsAllowed(code, _firmwareVersion, true)) return false;
        return ApplyPresetCode(code, options, persist);
    }

    private bool ApplyPresetCode(int code, FirmwareEffectParams? options, bool persist)
    {
        var def = FirmwareCodec.Find(code)!;
        lock (_gate)
        {
            if (_disposed || !EnsureWritableLocked()) return false;
            int brightness = Math.Clamp(options?.Brightness ?? Brightness(), 0, 100);
            int speed = def.HasSpeed ? Math.Clamp(options?.Speed ?? CurrentSpeed(), 1, 10) : CurrentSpeed();
            int direction = def.Direction != FirmwareDirectionKind.None
                ? FirmwareCodec.NormalizeDirection(def.Direction, options?.Direction ?? CurrentDirection())
                : 0;
            IReadOnlyList<RgbColor>? colors = null;
            if (def.EditableColor)
                colors = options?.Colors is { Count: > 0 } ? NormalizeColors(def.Color, options.Colors) : _colors;
            _software = false;
            if (!WriteAll(BuildPresetWrites(code, persist, brightness, speed, direction, colors))) return false;
            if (colors is { Count: > 0 }) _colors = colors;
            TongfangModeMarker.Clear();
            if (persist)
            {
                _persistedCustomFrame = null;
                _persistedCustomBrightness = 0;
            }
            ApplyNativePresetStateLocked(code, brightness, speed, direction);
            _controlState = DeviceControlState.FirmwareActive;
            _forceFullFrame = true;
            return true;
        }
    }

    private static RgbColor[] NormalizeColors(FirmwareColorBehavior behavior, IReadOnlyList<RgbColor> colors)
    {
        if (behavior == FirmwareColorBehavior.None || colors.Count == 0) return [];
        int limit = behavior == FirmwareColorBehavior.Single ? 1 : MaxPaletteColors;
        int count = Math.Min(colors.Count, limit);
        var result = new RgbColor[count];
        for (int i = 0; i < count; i++) result[i] = colors[i];
        return result;
    }

    private IReadOnlyList<RgbColor>? ColorsForEffect(int effectCode) =>
        FirmwareCodec.Find(effectCode) is { EditableColor: true } ? _colors : null;

    private int CurrentSpeed() => _lighting.Valid ? Math.Clamp(_lighting.Speed, 1, 10) : DefaultFirmwareSpeed;

    private int CurrentDirection() => _lighting.Valid ? _lighting.DirectionByte : DefaultFirmwareDirection;

    private void ApplyNativePresetStateLocked(int code, int brightness, int speed, int direction)
    {
        var def = FirmwareCodec.Find(code)!;
        byte speedByte = FirmwareCodec.SpeedByte(speed);
        byte brightnessByte = FirmwareCodec.BrightnessByte(brightness);
        _lighting = new FirmwareLightingReadback(true, 2, code,
            FirmwareCodec.SpeedFromByte(speedByte), FirmwareCodec.BrightnessFromByte(brightnessByte),
            FirmwareCodec.NormalizeDirection(def.Direction, direction), speedByte, brightnessByte);
        _state = SyncCurrentParamsLocked(_state with { ActivePreset = FirmwareCodec.PresetId(code) });
    }

    private FirmwareState SyncCurrentParamsLocked(FirmwareState state)
    {
        if (state.ActivePreset == null || !FirmwareCodec.TryParsePresetId(state.ActivePreset, out int code)
            || code == FirmwareCodec.CustomFrameCode)
            return state with { CurrentParams = null };
        var def = FirmwareCodec.Find(code);
        if (def == null || !FirmwareCodec.IsAllowed(code, _firmwareVersion, true))
            return state with { CurrentParams = null };
        int brightness = _lighting.Valid ? Math.Clamp(_lighting.Brightness, 0, 100) : 100;
        int speed = _lighting.Valid ? Math.Clamp(_lighting.Speed, 1, 10) : DefaultFirmwareSpeed;
        int direction = def.Direction == FirmwareDirectionKind.None
            ? 0
            : FirmwareCodec.NormalizeDirection(def.Direction, _lighting.Valid ? _lighting.DirectionByte : DefaultFirmwareDirection);
        IReadOnlyList<RgbColor> colors = def.EditableColor ? _colors ?? FirmwareCodec.DefaultColors : FirmwareCodec.DefaultColors;
        IReadOnlyList<RgbColor>? palette = def.Color switch
        {
            FirmwareColorBehavior.Single => [colors[0]],
            FirmwareColorBehavior.Palette7 => NormalizeColors(FirmwareColorBehavior.Palette7, colors),
            _ => null,
        };
        return state with
        {
            CurrentParams = new FirmwareEffectParams(
                brightness,
                def.HasSpeed ? speed : null,
                def.Direction != FirmwareDirectionKind.None ? direction : null,
                palette),
        };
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
            _state = _state with { ActivePreset = FirmwareCodec.PresetId(FirmwareCodec.CustomFrameCode), CurrentParams = null };
            _controlState = DeviceControlState.FirmwareActive;
            _forceFullFrame = true;
            return true;
        }
    }

    public bool HandBackToFirmware()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_faulted) return false;
            if (IsChannelAbandoned)
            {
                FaultLocked();
                return false;
            }
            if (!HandBackToFirmwareLocked()) return false;
            _software = false;
            TongfangModeMarker.Clear();
            _controlState = DeviceControlState.FirmwareActive;
            _forceFullFrame = true;
            return true;
        }
    }

    private bool HandBackToFirmwareLocked()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (_faulted) return false;
            if (IsRetainedNativePreset(_lighting))
            {
                bool written = WriteAll(FirmwareCodec.BuildPreservedWrites(_lighting, ColorsForEffect(_lighting.EffectCode), persist: false, _firmwareVersion, _featureReportLength, _outputReportLength));
                if (written) _state = SyncCurrentParamsLocked(_state with { ActivePreset = FirmwareCodec.PresetId(_lighting.EffectCode) });
                if (!written) continue;
                if (RefreshFirmwareLightingLocked() && IsRetainedNativePreset(_lighting)) return true;
                continue;
            }
            if (_persistedCustomFrame != null && IsCustomFrame(_lighting))
            {
                bool replayed = WriteAll(FirmwareCodec.BuildCustomFrameWrites(_persistedCustomFrame, _persistedCustomBrightness, persist: false, _featureReportLength, _outputReportLength));
                if (replayed && RefreshFirmwareLightingLocked() && IsCustomFrame(_lighting))
                {
                    _state = _state with { ActivePreset = FirmwareCodec.PresetId(FirmwareCodec.CustomFrameCode), CurrentParams = null };
                    return true;
                }
                _log?.Invoke(replayed
                    ? "交还固件：持久化自定义画面回读校验未通过，回退默认固件灯效"
                    : "交还固件：持久化自定义画面写入失败，回退默认固件灯效");
                if (_faulted) return false;
            }
            // 兜底灯效与原预设无关，不沿用其速度/方向/配色，避免写出不匹配的参数组合。
            int code = FallbackNativeEffect();
            bool fallbackWritten = WriteAll(FirmwareCodec.BuildEffectWrites(code, Brightness(), DefaultFirmwareSpeed, DefaultFirmwareDirection, null, persist: false, _firmwareVersion, _featureReportLength, _outputReportLength));
            if (fallbackWritten) _state = SyncCurrentParamsLocked(_state with { ActivePreset = FirmwareCodec.PresetId(code) });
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
            if (IsChannelAbandoned)
            {
                FaultLocked();
                return false;
            }
            List<HidWrite> writes;
            if (IsRetainedNativePreset(_lighting))
                writes = FirmwareCodec.BuildPreservedWrites(_lighting, ColorsForEffect(_lighting.EffectCode), persist: false, _firmwareVersion, _featureReportLength, _outputReportLength);
            else if (_persistedCustomFrame != null && IsCustomFrame(_lighting))
                writes = FirmwareCodec.BuildCustomFrameWrites(_persistedCustomFrame, _persistedCustomBrightness, persist: false, _featureReportLength, _outputReportLength);
            else
                writes = FirmwareCodec.BuildEffectWrites(FallbackNativeEffect(), Brightness(), DefaultFirmwareSpeed, DefaultFirmwareDirection, null, persist: false, _firmwareVersion, _featureReportLength, _outputReportLength);
            if (!WriteAll(writes, ignoreFault: true)) return false;
            _software = false;
            _faulted = false;
            TongfangModeMarker.Clear();
            _controlState = DeviceControlState.FirmwareActive;
            _forceFullFrame = true;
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
        return ApplyPresetCode(code, null, persist);
    }

    private int Brightness() => _lighting.Valid && _lighting.Brightness > 0 ? Math.Clamp(_lighting.Brightness, 1, 100)
        : _initialLighting.Valid && _initialLighting.Brightness > 0 ? Math.Clamp(_initialLighting.Brightness, 1, 100) : 100;

    private List<HidWrite> BuildPresetWrites(int code, bool persist, int? brightness = null, int? speed = null,
        int? direction = null, IReadOnlyList<RgbColor>? colors = null)
    {
        var def = FirmwareCodec.Find(code)!;
        int light = brightness ?? (_initialLighting.Valid && _initialLighting.Brightness > 0 ? Math.Clamp(_initialLighting.Brightness, 1, 100) : 100);
        int spd = speed ?? (_initialLighting.Valid ? Math.Clamp(_initialLighting.Speed, 1, 10) : DefaultFirmwareSpeed);
        int dir = direction ?? FirmwareCodec.NormalizeDirection(def.Direction, _initialLighting.Valid ? _initialLighting.DirectionByte : DefaultFirmwareDirection);
        return FirmwareCodec.BuildEffectWrites(code, light, spd, dir, colors, persist, _firmwareVersion, _featureReportLength, _outputReportLength);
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
        if (_actor.WriteAll(writes, out applied)) return true;
        if (ignoreFault) FaultLocked();
        else NoteWriteFailureLocked();
        return false;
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
        _actor.Dispose();
        _channel.Dispose();
    }
}
