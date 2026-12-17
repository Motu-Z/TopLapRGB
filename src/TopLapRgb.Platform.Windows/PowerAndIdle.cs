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

public sealed class GlobalIdleMonitor
{
    private uint _lastInputTick;
    private bool _primed;

    public TimeSpan IdleTime
    {
        get
        {
            if (!GetLastInputInfo(out var info)) return TimeSpan.Zero;
            return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.dwTime));
        }
    }

    public bool Poll()
    {
        if (!GetLastInputInfo(out var info)) return false;
        return Observe(ref _lastInputTick, ref _primed, info.dwTime);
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
    private static extern bool GetLastInputInfo(out LastInputInfo info);
}
