using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>
/// 同方 EC 单区 RGB 键盘：原厂效果直控（固定色 / 7 色呼吸 / 硬件彩虹，4 档亮度）。
/// 交还 / 释放只停止软件流，设备保持最后下发的原厂效果；0x78C 只改高 4 位并保留 0x0D，0x767 只动 Rainbow/Latch 位。
/// </summary>
public sealed class EcSingleZoneKeyboardDevice : ILightingDevice, INativeEffectDevice
{
    public const string Id = "tongfang-ec-keyboard";
    public const string KeyValue = "ec:tongfang:keyboard";

    private readonly IEcByteAccess _ec;
    private readonly object _gate = new();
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
            if (!_ec.TryReadByte(EcSingleZoneKeyboardProtocol.RegBacklight, out _))
            {
                _faulted = true;
                return false;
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
            if (_disposed || _faulted || !_streaming) return false;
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

    /// <summary>交还 / 退出不写默认值，设备保持最后下发的原厂效果。</summary>
    public bool HandBackToFirmware()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _streaming = false;
            return true;
        }
    }

    public bool HandBackBestEffort() => HandBackToFirmware();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _streaming = false;
        }
    }

    private bool WriteMasked(int address, byte mask, byte value)
    {
        if (!_ec.TryReadByte(address, out byte current)) return false;
        return _ec.TryWriteByte(address, (byte)((current & ~mask) | (value & mask)));
    }
}
