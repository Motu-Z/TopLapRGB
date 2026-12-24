using TopLapRgb.Core;

namespace TopLapRgb.Drivers.Tongfang;

/// <summary>机械革命苍龙/耀世（X6 主板）EC Logo：软件流固定单色模式与满亮度档，颜色按 0..50 raw 量化；交还时恢复进入前快照。</summary>
public sealed class EcLogoDevice : ILightingDevice
{
    public const string Id = "tongfang-ec-logo";
    public const string KeyValue = "ec:tongfang:mro57:logo";

    private readonly IEcByteAccess _ec;
    private readonly object _gate = new();
    private Snapshot? _baseline;
    private bool _streaming;
    private bool _faulted;
    private bool _disposed;
    private bool _modeApplied;
    private int _lastR = -1;
    private int _lastG = -1;
    private int _lastB = -1;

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
            DefaultName: "EC Logo（X6 主板）",
            SupportedEffects: ["static", "breathing", "color-cycle"]);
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
            _modeApplied = false;
            _lastR = _lastG = _lastB = -1;
            return true;
        }
    }

    public bool ReenterSoftwareStreaming() => BeginSoftwareStreaming();

    public void StopSoftwareStreaming()
    {
        lock (_gate)
        {
            _streaming = false;
            _modeApplied = false;
        }
    }

    public bool SubmitFrame(ReadOnlySpan<LinearRgba> frame)
    {
        lock (_gate)
        {
            if (_disposed || _faulted || !_streaming || _baseline == null) return false;
            if (frame.Length == 0) return true;
            RgbColor pwm = frame[0].ToPwm();
            int r = EcLogoProtocol.ToRaw(pwm.R);
            int g = EcLogoProtocol.ToRaw(pwm.G);
            int b = EcLogoProtocol.ToRaw(pwm.B);
            if (_modeApplied && r == _lastR && g == _lastG && b == _lastB) return true;
            if (!ApplyLocked(r, g, b))
            {
                _faulted = true;
                return false;
            }
            _lastR = r;
            _lastG = g;
            _lastB = b;
            _modeApplied = true;
            return true;
        }
    }

    public bool HandBackToFirmware()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            _streaming = false;
            _modeApplied = false;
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
            _modeApplied = false;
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

    private bool ApplyLocked(int r, int g, int b)
    {
        if (!_modeApplied)
        {
            if (!WriteMasked(EcLogoProtocol.RegMode, EcLogoProtocol.ModeMixBit, 0)) return false;
            if (!WriteMasked(EcLogoProtocol.RegBreathing, EcLogoProtocol.BreathingMask, 0)) return false;
            if (!_ec.TryWriteByte(EcLogoProtocol.RegRed, (byte)r)) return false;
            if (!_ec.TryWriteByte(EcLogoProtocol.RegGreen, (byte)g)) return false;
            if (!_ec.TryWriteByte(EcLogoProtocol.RegBlue, (byte)b)) return false;
            if (!WriteMasked(EcLogoProtocol.RegControl, EcLogoProtocol.BrightnessMask,
                EcLogoProtocol.BrightnessBits(EcLogoProtocol.BrightnessFull))) return false;
        }
        else
        {
            if (r != _lastR && !_ec.TryWriteByte(EcLogoProtocol.RegRed, (byte)r)) return false;
            if (g != _lastG && !_ec.TryWriteByte(EcLogoProtocol.RegGreen, (byte)g)) return false;
            if (b != _lastB && !_ec.TryWriteByte(EcLogoProtocol.RegBlue, (byte)b)) return false;
        }
        return _ec.TryReadByte(EcLogoProtocol.RegApply, out byte apply)
            && _ec.TryWriteByte(EcLogoProtocol.RegApply, (byte)(apply | EcLogoProtocol.ApplyBit));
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
