using System.Runtime.InteropServices;
using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

public sealed class SystemPowerStatusMonitor
{
    public PowerEnv Current { get; private set; } = PowerEnv.AC;
    public bool HasBattery { get; private set; }
    public int BatteryPercent { get; private set; } = -1;
    public event Action<PowerEnv>? Changed;

    public SystemPowerStatusMonitor() => Poll();

    public void Poll()
    {
        if (!GetSystemPowerStatus(out var status)) return;
        var env = Map(status.ACLineStatus, status.BatteryFlag);
        HasBattery = (status.BatteryFlag & 0x80) == 0 && status.BatteryFlag != 255;
        BatteryPercent = HasBattery ? (status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : -1) : -1;
        if (env == Current) return;
        Current = env;
        Changed?.Invoke(env);
    }

    public static PowerEnv Map(byte acLineStatus, byte batteryFlag)
    {
        if ((batteryFlag & 0x80) != 0 || batteryFlag == 255) return PowerEnv.None;
        return acLineStatus == 0 ? PowerEnv.DC : PowerEnv.AC;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}

/// <summary>电源状态去抖：候选值连续稳定指定秒数后才应用。</summary>
public sealed class PowerStateDebouncer
{
    private readonly double _stableSeconds;
    private PowerEnv _candidate = PowerEnv.None;
    private double _candidateSince = -1;

    public PowerStateDebouncer(double stableSeconds = 8.0) => _stableSeconds = stableSeconds < 0 ? 0 : stableSeconds;

    public PowerEnv? Observe(PowerEnv current, PowerEnv applied, double nowSeconds)
    {
        if (current == applied)
        {
            _candidateSince = -1;
            return null;
        }
        if (current != _candidate || _candidateSince < 0)
        {
            _candidate = current;
            _candidateSince = nowSeconds;
            return null;
        }
        if (nowSeconds - _candidateSince < _stableSeconds) return null;
        _candidateSince = -1;
        return current;
    }
}

public sealed class GlobalIdleMonitor
{
    private uint _lastInputTick;
    private bool _primed;

    public TimeSpan IdleTime
    {
        get
        {
            if (!TryGetLastInputInfo(out var info)) return TimeSpan.Zero;
            return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
        }
    }

    public bool Poll()
    {
        if (!TryGetLastInputInfo(out var info)) return false;
        return Observe(ref _lastInputTick, ref _primed, info.dwTime);
    }

    private static bool TryGetLastInputInfo(out LastInputInfo info)
    {
        info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info);
    }

    public static bool Observe(ref uint lastTick, ref bool primed, uint currentTick)
    {
        if (!primed)
        {
            primed = true;
            lastTick = currentTick;
            return false;
        }
        if (currentTick == lastTick) return false;
        lastTick = currentTick;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);
}
