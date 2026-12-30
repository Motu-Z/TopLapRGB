using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>同方 EC 直控灯带：无 USB 7001 时经 EC 寄存器控制 AC/DC 灯带（单色 / 呼吸 / 混色）。</summary>
public sealed class EcLightbarDevice : ILightingDevice, INativeEffectDevice
{
    public const string Id = "tongfang-ec-lightbar";
    public const string KeyValue = "ec:tongfang:lightbar";

    private readonly IEcByteAccess _ec;
    private readonly object _gate = new();
    private bool _streaming;
    private bool _faulted;
    private bool _disposed;

    public EcLightbarDevice(IEcByteAccess ec, DeviceKey key)
    {
        _ec = ec;
        Key = key;
        Capabilities = new DeviceCapabilities(
            HwCapability.None,
            1,
            DeviceFormFactor.LightBar,
            IsBuiltIn: true,
            SupportsLayers: true,
            SupportsMask: false,
            DefaultName: "EC Lightbar",
            SupportedEffects: ["static", "breathing", "color-cycle"],
            EffectParams: new Dictionary<string, EffectParamSupport>
            {
                ["static"] = new("rgb", Speed: false, Brightness: true),
                ["breathing"] = new("rgb", Speed: false, Brightness: true),
                ["color-cycle"] = new("none", Speed: false, Brightness: true),
            },
            BrightnessSteps: EcLightbarProtocol.BrightnessFull,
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

    public static bool TryReadStatus(IEcByteReader ec, out EcLightbarStatus status)
    {
        status = default!;
        if (!ec.TryReadByte(EcLightbarProtocol.AcControl, out byte control)
            || !ec.TryReadByte(EcLightbarProtocol.AcRed, out byte red)
            || !ec.TryReadByte(EcLightbarProtocol.AcGreen, out byte green)
            || !ec.TryReadByte(EcLightbarProtocol.AcBlue, out byte blue))
            return false;
        status = new EcLightbarStatus(EcLightbarProtocol.IsOn(control), red / 2, green / 2, blue / 2, control);
        return true;
    }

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
            _streaming = true;
            return true;
        }
    }

    public bool ReenterSoftwareStreaming() => BeginSoftwareStreaming();

    public void StopSoftwareStreaming()
    {
        lock (_gate) _streaming = false;
    }

    /// <summary>其他灯光设备走原厂效果，不参与逐帧提交。</summary>
    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame) => true;

    public bool ApplyNativeEffect(NativeEffectRequest request)
    {
        lock (_gate)
        {
            if (_disposed || _faulted || !_streaming) return false;
            bool ok = !request.Enabled || request.Brightness <= 0f
                ? SetPowerLocked(false)
                : ApplyEffectLocked(request);
            if (!ok)
            {
                _faulted = true;
                return false;
            }
            return true;
        }
    }

    private bool SetPowerLocked(bool on)
    {
        if (!_ec.TryReadByte(EcLightbarProtocol.AcControl, out byte acOld)
            || !_ec.TryReadByte(EcLightbarProtocol.DcControl, out byte dcOld))
            return false;
        byte ac = EcLightbarProtocol.PowerControl(acOld, on);
        byte dc = EcLightbarProtocol.PowerControl(dcOld, on);
        if (!_ec.TryWriteByte(EcLightbarProtocol.AcControl, ac)
            || !_ec.TryWriteByte(EcLightbarProtocol.DcControl, dc))
            return false;
        return VerifyControlsLocked(ac, dc);
    }

    private bool ApplyEffectLocked(NativeEffectRequest request)
    {
        if (!_ec.TryReadByte(EcLightbarProtocol.AcControl, out byte acOld)
            || !_ec.TryReadByte(EcLightbarProtocol.DcControl, out byte dcOld))
            return false;
        byte ac = EcLightbarProtocol.EffectControl(acOld, request.Effect);
        byte dc = EcLightbarProtocol.EffectControl(dcOld, request.Effect);
        if (!_ec.TryWriteByte(EcLightbarProtocol.AcControl, ac)
            || !_ec.TryWriteByte(EcLightbarProtocol.DcControl, dc))
            return false;

        int step = Math.Clamp((int)MathF.Round(request.Brightness * EcLightbarProtocol.BrightnessFull), 1, EcLightbarProtocol.BrightnessFull);
        RgbColor color = RgbColor.FromHex(request.Color);
        byte red = (byte)EcLightbarProtocol.ScaleChannel(color.R, step);
        byte green = (byte)EcLightbarProtocol.ScaleChannel(color.G, step);
        byte blue = (byte)EcLightbarProtocol.ScaleChannel(color.B, step);
        if (!_ec.TryWriteByte(EcLightbarProtocol.AcRed, red)
            || !_ec.TryWriteByte(EcLightbarProtocol.AcGreen, green)
            || !_ec.TryWriteByte(EcLightbarProtocol.AcBlue, blue)
            || !_ec.TryWriteByte(EcLightbarProtocol.DcRed, red)
            || !_ec.TryWriteByte(EcLightbarProtocol.DcGreen, green)
            || !_ec.TryWriteByte(EcLightbarProtocol.DcBlue, blue))
            return false;
        return VerifyControlsLocked(ac, dc);
    }

    private bool VerifyControlsLocked(byte ac, byte dc) =>
        _ec.TryReadByte(EcLightbarProtocol.AcControl, out byte acRead)
        && _ec.TryReadByte(EcLightbarProtocol.DcControl, out byte dcRead)
        && acRead == ac
        && dcRead == dc;

    /// <summary>不可回读快照交还，不写默认值；设备保持最后下发的原厂效果。</summary>
    public bool HandBackToFirmware()
    {
        lock (_gate)
        {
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
}

public sealed record EcLightbarStatus(bool On, int Red, int Green, int Blue, byte Control);
