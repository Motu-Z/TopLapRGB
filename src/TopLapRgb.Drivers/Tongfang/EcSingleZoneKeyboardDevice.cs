using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>
/// 同方 EC 单区 RGB 键盘：原厂效果直控（固定色 / 7 色呼吸 / 硬件彩虹，4 档亮度）。
/// 进入接管前捕获原厂寄存器快照，交还/释放时恢复；0x78C 只改高 4 位并保留 0x0D，0x767 只动 Rainbow/Latch 位。
/// </summary>
public sealed class EcSingleZoneKeyboardDevice : ILightingDevice, INativeEffectDevice
{
    public const string Id = "tongfang-ec-keyboard";
    public const string KeyValue = "ec:tongfang:keyboard";

    private readonly IEcByteAccess _ec;
    private readonly object _gate = new();
    private Snapshot? _baseline;
    private bool _streaming;
    private bool _faulted;
    private bool _disposed;

    public EcSingleZoneKeyboardDevice(IEcByteAccess ec, DeviceKey key)
    {
        _ec = ec;
        Key = key;
        Capabilities = new DeviceCapabilities(
            HwCapability.None,
            1,
            DeviceFormFactor.Keyboard,
            IsBuiltIn: true,
            SupportsLayers: true,
            SupportsMask: false,
            DefaultName: "EC Keyboard",
            SupportedEffects: ["static", "breathing", "color-cycle"],
            EffectParams: new Dictionary<string, EffectParamSupport>
            {
                ["static"] = new("rgb", Speed: false, Brightness: true),
                ["breathing"] = new("preset", Speed: false, Brightness: true),
                ["color-cycle"] = new("none", Speed: false, Brightness: true),
            },
            BrightnessSteps: EcSingleZoneKeyboardProtocol.BrightnessFull,
            NativeEffects: new Dictionary<string, string>
            {
                ["static"] = "单色",
                ["breathing"] = "呼吸",
                ["color-cycle"] = "混色",
            });
    }

    public DeviceKey Key { get; }
    public string DriverId => Id;
    public DeviceCapabilities Capabilities { get; }
    public IFirmwareController? Firmware => null;

    public static bool TryReadStatus(IEcByteReader ec, out EcSingleZoneKeyboardStatus status) =>
        EcSingleZoneKeyboardProtocol.TryReadState(ec, out status);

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
            if (_baseline == null)
            {
                if (!TryCapture(out Snapshot snapshot))
                {
                    _faulted = true;
                    return false;
                }
                _baseline = snapshot;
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

    /// <summary>键盘走原厂效果，不参与逐帧提交。</summary>
    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame) => true;

    public bool ApplyNativeEffect(NativeEffectRequest request)
    {
        lock (_gate)
        {
            if (_disposed || _faulted || !_streaming || _baseline == null) return false;
            bool ok = !request.Enabled || request.Brightness <= 0f
                ? ApplyOffLocked()
                : ApplyEffectLocked(request);
            if (!ok)
            {
                _faulted = true;
                return false;
            }
            return true;
        }
    }

    private bool ApplyOffLocked()
    {
        if (!WriteMasked(EcSingleZoneKeyboardProtocol.RegTrigger, EcSingleZoneKeyboardProtocol.TriggerRainbowBit, 0)) return false;
        if (!WriteMasked(EcSingleZoneKeyboardProtocol.RegBreathing, EcSingleZoneKeyboardProtocol.BreathingMask, 0)) return false;
        if (!_ec.TryReadByte(EcSingleZoneKeyboardProtocol.RegBacklight, out byte current)) return false;
        byte next = EcSingleZoneKeyboardProtocol.OffBacklight(current);
        if (!_ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegBacklight, next)) return false;
        if (!WriteRgb(0, 0, 0)) return false;
        return VerifyStateLocked(expectedOn: false);
    }

    private bool ApplyEffectLocked(NativeEffectRequest request)
    {
        if (!_ec.TryReadByte(EcSingleZoneKeyboardProtocol.RegBacklight, out byte current)) return false;
        int step = Math.Clamp((int)MathF.Round(request.Brightness * EcSingleZoneKeyboardProtocol.BrightnessFull), 1, EcSingleZoneKeyboardProtocol.BrightnessFull);
        byte next = EcSingleZoneKeyboardProtocol.OnBacklight(current, step);
        if (!_ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegBacklight, next)) return false;
        bool ok = request.Effect switch
        {
            "breathing" => ApplyBreathingLocked(request.Color),
            "color-cycle" => ApplyColorCycleLocked(),
            _ => ApplyStaticLocked(request.Color),
        };
        return ok && VerifyStateLocked(expectedOn: true);
    }

    private bool ApplyStaticLocked(string hex)
    {
        var (r, g, b) = EcSingleZoneKeyboardProtocol.ScaleColor(RgbColor.FromHex(hex));
        return WriteMasked(EcSingleZoneKeyboardProtocol.RegTrigger, EcSingleZoneKeyboardProtocol.TriggerRainbowBit, 0)
            && WriteMasked(EcSingleZoneKeyboardProtocol.RegBreathing, EcSingleZoneKeyboardProtocol.BreathingMask, 0)
            && WriteRgb(r, g, b)
            && WriteMasked(EcSingleZoneKeyboardProtocol.RegTrigger, EcSingleZoneKeyboardProtocol.TriggerLatchBit, EcSingleZoneKeyboardProtocol.TriggerLatchBit);
    }

    private bool ApplyBreathingLocked(string hex)
    {
        byte code = EcLogoProtocol.NearestPalette(hex);
        return WriteMasked(EcSingleZoneKeyboardProtocol.RegTrigger, EcSingleZoneKeyboardProtocol.TriggerRainbowBit, 0)
            && WriteMasked(EcSingleZoneKeyboardProtocol.RegBreathing, EcSingleZoneKeyboardProtocol.BreathingMask, code);
    }

    private bool ApplyColorCycleLocked()
    {
        return WriteMasked(EcSingleZoneKeyboardProtocol.RegBreathing, EcSingleZoneKeyboardProtocol.BreathingMask, 0)
            && WriteRgb(0, 0, 0)
            && WriteMasked(EcSingleZoneKeyboardProtocol.RegTrigger, EcSingleZoneKeyboardProtocol.TriggerRainbowBit, EcSingleZoneKeyboardProtocol.TriggerRainbowBit);
    }

    private bool VerifyStateLocked(bool expectedOn) =>
        EcSingleZoneKeyboardProtocol.TryReadState(_ec, out EcSingleZoneKeyboardStatus status) && status.On == expectedOn;

    private bool WriteRgb(byte red, byte green, byte blue) =>
        _ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegRed, red)
        && _ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegGreen, green)
        && _ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegBlue, blue);

    public bool HandBackToFirmware()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _streaming = false;
            if (_baseline is not { } baseline) return true;
            if (RestoreLocked(baseline))
            {
                _baseline = null;
                return true;
            }
            _faulted = true;
            return false;
        }
    }

    public bool HandBackBestEffort()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _streaming = false;
            if (_baseline is not { } baseline) return true;
            bool ok = RestoreLocked(baseline);
            _baseline = null;
            return ok;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _streaming = false;
            if (_baseline is { } baseline)
            {
                try { RestoreLocked(baseline); } catch { }
                _baseline = null;
            }
        }
    }

    private bool RestoreLocked(Snapshot baseline)
    {
        if (!_ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegTrigger, baseline.Trigger)) return false;
        if (!_ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegBreathing, baseline.Breathing)) return false;
        if (!_ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegRed, baseline.Red)) return false;
        if (!_ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegGreen, baseline.Green)) return false;
        if (!_ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegBlue, baseline.Blue)) return false;
        return _ec.TryWriteByte(EcSingleZoneKeyboardProtocol.RegBacklight, baseline.Backlight);
    }

    private bool WriteMasked(int address, byte mask, byte value)
    {
        if (!_ec.TryReadByte(address, out byte current)) return false;
        return _ec.TryWriteByte(address, (byte)((current & ~mask) | (value & mask)));
    }

    private bool TryCapture(out Snapshot snapshot)
    {
        snapshot = default;
        if (!_ec.TryReadByte(EcSingleZoneKeyboardProtocol.RegBacklight, out byte backlight)
            || !_ec.TryReadByte(EcSingleZoneKeyboardProtocol.RegTrigger, out byte trigger)
            || !_ec.TryReadByte(EcSingleZoneKeyboardProtocol.RegBreathing, out byte breathing)
            || !_ec.TryReadByte(EcSingleZoneKeyboardProtocol.RegRed, out byte red)
            || !_ec.TryReadByte(EcSingleZoneKeyboardProtocol.RegGreen, out byte green)
            || !_ec.TryReadByte(EcSingleZoneKeyboardProtocol.RegBlue, out byte blue))
            return false;
        snapshot = new Snapshot(backlight, trigger, breathing, red, green, blue);
        return true;
    }

    private readonly record struct Snapshot(byte Backlight, byte Trigger, byte Breathing, byte Red, byte Green, byte Blue);
}
