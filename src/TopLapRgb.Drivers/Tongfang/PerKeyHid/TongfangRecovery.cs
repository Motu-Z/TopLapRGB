namespace TopLapRgb.Drivers.Tongfang;

internal enum DeviceControlState : byte
{
    Idle = 0,
    SoftwareActive = 1,
    FirmwareActive = 2,
    IdleSleeping = 3,
    RecoveryPending = 4,
    Disconnected = 5,
    OutcomeUnknown = 6,
}

internal enum DeviceProbeResult : byte
{
    Unchanged = 0,
    BrightnessAdopted = 1,
    JitterIgnored = 2,
    YieldedToFirmware = 3,
    OffConfirmed = 4,
    Disconnected = 5,
    OutcomeUnknown = 6,
}

/// <summary>0x88 回读的 6 字节载荷：EffectId, Speed(标记位), Brightness, Color, Direction, Reserved。</summary>
internal readonly record struct EffectReadback(byte EffectId, byte Speed, byte Brightness, byte Color, byte Direction, byte Reserved)
{
    public const byte SoftwareEffectId = 0x33;
    public const byte SoftwareMarker = 0x00;
    // 0xF0 在 X6 主板固件上的全部触发条件待真机验证，目前仅按软件熄灯/活跃态标记识别。
    public const byte IdleOffMarker = 0xF0;

    public static readonly EffectReadback Off = default;

    public bool IsOff => this == Off;
    public bool IsSoftwareMarker => EffectId == SoftwareEffectId && Speed is SoftwareMarker or IdleOffMarker;
    public bool IsSoftwareOffMarker => EffectId == SoftwareEffectId && Speed == IdleOffMarker;
    public bool IsExternalEffect => EffectId != 0x00 && EffectId != SoftwareEffectId;
}

/// <summary>电源边沿后的 30s 观察窗与 1.5s/3s 主动对账调度（毫秒时间注入，零分配）。</summary>
internal struct PowerObservationWindow
{
    public const long SettleMs = 30_000;
    public const long FirstReconcileMs = 1_500;
    public const long SecondReconcileMs = 3_000;

    private long _settlingUntil;
    private long _firstDue;
    private long _secondDue;
    private byte _step;
    private bool _armed;

    public long SettlingUntil => _settlingUntil;

    public void Open(long nowMs)
    {
        _settlingUntil = nowMs + SettleMs;
        _firstDue = nowMs + FirstReconcileMs;
        _secondDue = nowMs + SecondReconcileMs;
        _step = 0;
        _armed = true;
    }

    public bool IsSettling(long nowMs) => _armed && nowMs < _settlingUntil;

    public bool TryTakeDue(long nowMs)
    {
        if (!_armed) return false;
        if (_step == 0 && nowMs >= _firstDue)
        {
            _step = 1;
            return true;
        }
        if (_step == 1 && nowMs >= _secondDue)
        {
            _step = 2;
            _armed = false;
            return true;
        }
        return false;
    }
}
