using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>
/// 机械革命苍龙/耀世（X6 主板）EC Logo：原厂效果直控（固定色 / 7 色呼吸 / 硬件彩虹，4 档亮度）。
/// 进入接管前捕获原厂寄存器快照，交还/释放时恢复快照；0x767 只动 Logo/Rainbow 位，不碰键盘提交位。
/// </summary>
public sealed class EcLogoDevice : ILightingDevice, INativeEffectDevice
{
    public const string Id = "tongfang-ec-logo";
    public const string KeyValue = "ec:tongfang:mro57:logo";

    private static readonly (byte Code, int R, int G, int B)[] Palette =
    [
        (1, 255, 255, 255),
        (2, 255, 0, 0),
        (3, 0, 255, 0),
        (4, 0, 0, 255),
        (5, 255, 255, 0),
        (6, 136, 0, 255),
        (7, 0, 255, 255),
    ];

    private readonly IEcByteAccess _ec;
    private readonly object _gate = new();
    private Snapshot? _baseline;
    private bool _streaming;
    private bool _faulted;
    private bool _disposed;

    public EcLogoDevice(IEcByteAccess ec, DeviceKey key)
    {
        _ec = ec;
        Key = key;
        Capabilities = new DeviceCapabilities(
            HwCapability.None,
            1,
            DeviceFormFactor.Logo,
            IsBuiltIn: true,
            SupportsLayers: true,
            SupportsMask: false,
            DefaultName: "笔记本 Logo",
            SupportedEffects: ["static", "breathing", "color-cycle"],
            EffectParams: new Dictionary<string, EffectParamSupport>
            {
                ["static"] = new("rgb", Speed: false, Brightness: true),
                ["breathing"] = new("preset", Speed: false, Brightness: true),
                ["color-cycle"] = new("none", Speed: false, Brightness: true),
            },
            BrightnessSteps: EcLogoProtocol.BrightnessFull,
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

    public static bool TryReadStatus(IEcByteReader ec, out EcLogoStatus status)
    {
        status = default!;
        if (!ec.TryReadByte(EcLogoProtocol.ProjectIdAddress, out byte project)
            || !ec.TryReadByte(EcLogoProtocol.RegControl, out byte control)
            || !ec.TryReadByte(EcLogoProtocol.RegMode, out byte mode)
            || !ec.TryReadByte(EcLogoProtocol.RegBreathing, out byte breathing)
            || !ec.TryReadByte(EcLogoProtocol.RegRed, out byte red)
            || !ec.TryReadByte(EcLogoProtocol.RegGreen, out byte green)
            || !ec.TryReadByte(EcLogoProtocol.RegBlue, out byte blue))
            return false;
        int color = breathing & EcLogoProtocol.BreathingMask;
        string effect = (mode & EcLogoProtocol.ModeMixBit) != 0 ? "mix" : color != 0 ? "breathing" : "single";
        status = new EcLogoStatus(project, (control & EcLogoProtocol.ControlSupportBit) != 0,
            (control & EcLogoProtocol.BrightnessMask) >> 5, effect, color, red, green, blue);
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
            if (_baseline == null)
            {
                if (!TryCapture(out Snapshot snapshot) || (snapshot.Control & EcLogoProtocol.ControlSupportBit) == 0)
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

    /// <summary>辅助设备走原厂效果，不参与逐帧提交。</summary>
    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame) => true;

    public bool ApplyNativeEffect(NativeEffectRequest request)
    {
        lock (_gate)
        {
            if (_disposed || _faulted || !_streaming || _baseline == null) return false;
            if (!request.Enabled || request.Brightness <= 0f)
            {
                if (!WriteMasked(EcLogoProtocol.RegControl, EcLogoProtocol.BrightnessMask, 0) || !ApplyCommit())
                {
                    _faulted = true;
                    return false;
                }
                return true;
            }
            int step = Math.Clamp((int)MathF.Round(request.Brightness * EcLogoProtocol.BrightnessFull), 1, EcLogoProtocol.BrightnessFull);
            bool ok = request.Effect switch
            {
                "breathing" => ApplyBreathingLocked(request.Color, step),
                "color-cycle" => ApplyRainbowLocked(step),
                _ => ApplySingleLocked(request.Color, step),
            };
            if (!ok || !ApplyCommit())
            {
                _faulted = true;
                return false;
            }
            return true;
        }
    }

    private bool ApplySingleLocked(string hex, int step)
    {
        RgbColor color = RgbColor.FromHex(hex);
        return WriteMasked(EcLogoProtocol.RegBreathing, EcLogoProtocol.BreathingMask, 0)
            && _ec.TryWriteByte(EcLogoProtocol.RegRed, (byte)EcLogoProtocol.ToRaw(color.R))
            && _ec.TryWriteByte(EcLogoProtocol.RegGreen, (byte)EcLogoProtocol.ToRaw(color.G))
            && _ec.TryWriteByte(EcLogoProtocol.RegBlue, (byte)EcLogoProtocol.ToRaw(color.B))
            && WriteMasked(EcLogoProtocol.RegMode, EcLogoProtocol.ModeMixBit | EcLogoProtocol.LogoBit, EcLogoProtocol.LogoBit)
            && WriteMasked(EcLogoProtocol.RegControl, EcLogoProtocol.BrightnessMask, EcLogoProtocol.BrightnessBits(step));
    }

    private bool ApplyBreathingLocked(string hex, int step)
    {
        byte code = NearestPalette(hex);
        return WriteMasked(EcLogoProtocol.RegBreathing, EcLogoProtocol.BreathingMask, code)
            && _ec.TryWriteByte(EcLogoProtocol.RegRed, 0)
            && _ec.TryWriteByte(EcLogoProtocol.RegGreen, 0)
            && _ec.TryWriteByte(EcLogoProtocol.RegBlue, 0)
            && WriteMasked(EcLogoProtocol.RegMode, EcLogoProtocol.ModeMixBit | EcLogoProtocol.LogoBit, EcLogoProtocol.LogoBit)
            && WriteMasked(EcLogoProtocol.RegControl, EcLogoProtocol.BrightnessMask, EcLogoProtocol.BrightnessBits(step));
    }

    private bool ApplyRainbowLocked(int step)
    {
        return WriteMasked(EcLogoProtocol.RegBreathing, EcLogoProtocol.BreathingMask, 0)
            && _ec.TryWriteByte(EcLogoProtocol.RegRed, 0)
            && _ec.TryWriteByte(EcLogoProtocol.RegGreen, 0)
            && _ec.TryWriteByte(EcLogoProtocol.RegBlue, 0)
            && WriteMasked(EcLogoProtocol.RegMode, EcLogoProtocol.ModeMixBit | EcLogoProtocol.LogoBit, EcLogoProtocol.ModeMixBit | EcLogoProtocol.LogoBit)
            && WriteMasked(EcLogoProtocol.RegControl, EcLogoProtocol.BrightnessMask, EcLogoProtocol.BrightnessBits(step));
    }

    private static byte NearestPalette(string hex)
    {
        RgbColor color = RgbColor.FromHex(hex);
        byte best = 1;
        int bestDistance = int.MaxValue;
        foreach ((byte code, int r, int g, int b) in Palette)
        {
            int dr = color.R - r;
            int dg = color.G - g;
            int db = color.B - b;
            int distance = dr * dr + dg * dg + db * db;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = code;
            }
        }
        return best;
    }

    private bool ApplyCommit()
    {
        if (!_ec.TryReadByte(EcLogoProtocol.RegApply, out byte apply)) return false;
        return _ec.TryWriteByte(EcLogoProtocol.RegApply, (byte)(apply | EcLogoProtocol.ApplyBit));
    }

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
        if (!WriteMasked(EcLogoProtocol.RegMode, EcLogoProtocol.ModeMixBit, (byte)(baseline.Mode & EcLogoProtocol.ModeMixBit))) return false;
        if (!WriteMasked(EcLogoProtocol.RegBreathing, EcLogoProtocol.BreathingMask, (byte)(baseline.Breathing & EcLogoProtocol.BreathingMask))) return false;
        if (!_ec.TryWriteByte(EcLogoProtocol.RegRed, baseline.Red)) return false;
        if (!_ec.TryWriteByte(EcLogoProtocol.RegGreen, baseline.Green)) return false;
        if (!_ec.TryWriteByte(EcLogoProtocol.RegBlue, baseline.Blue)) return false;
        if (!WriteMasked(EcLogoProtocol.RegControl, EcLogoProtocol.BrightnessMask,
            (byte)(baseline.Control & EcLogoProtocol.BrightnessMask))) return false;
        return _ec.TryWriteByte(EcLogoProtocol.RegApply, (byte)(baseline.Apply | EcLogoProtocol.ApplyBit));
    }

    private bool WriteMasked(int address, byte mask, byte value)
    {
        if (!_ec.TryReadByte(address, out byte current)) return false;
        return _ec.TryWriteByte(address, (byte)((current & ~mask) | (value & mask)));
    }

    private bool TryCapture(out Snapshot snapshot)
    {
        snapshot = default;
        if (!_ec.TryReadByte(EcLogoProtocol.RegMode, out byte mode)
            || !_ec.TryReadByte(EcLogoProtocol.RegBreathing, out byte breathing)
            || !_ec.TryReadByte(EcLogoProtocol.RegRed, out byte red)
            || !_ec.TryReadByte(EcLogoProtocol.RegGreen, out byte green)
            || !_ec.TryReadByte(EcLogoProtocol.RegBlue, out byte blue)
            || !_ec.TryReadByte(EcLogoProtocol.RegControl, out byte control)
            || !_ec.TryReadByte(EcLogoProtocol.RegApply, out byte apply))
            return false;
        snapshot = new Snapshot(mode, breathing, red, green, blue, control, apply);
        return true;
    }

    private readonly record struct Snapshot(byte Mode, byte Breathing, byte Red, byte Green, byte Blue, byte Control, byte Apply);
}

public sealed record EcLogoStatus(byte ProjectId, bool Supported, int Brightness, string Effect, int BreathingColor, byte Red, byte Green, byte Blue);
