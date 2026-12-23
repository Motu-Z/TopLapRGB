using System.Runtime.InteropServices;
using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

/// <summary>系统挂起/恢复通知：走 PowerRegisterSuspendResumeNotification 回调，不依赖窗口或消息循环。</summary>
public sealed class SuspendResumeNotification : IDisposable
{
    private const uint DeviceNotifyCallback = 2;
    private const uint PbtApmSuspend = 0x0004;
    private const uint PbtApmResumeSuspend = 0x0007;
    private const uint PbtApmResumeAutomatic = 0x0012;

    private readonly Action _onSuspend;
    private readonly Action _onResume;
    private nint _registration;
    private unsafe DeviceNotifySubscribeParameters* _parameters;
    private GCHandle _self;
    private bool _disposed;

    public SuspendResumeNotification(Action onSuspend, Action onResume)
    {
        _onSuspend = onSuspend;
        _onResume = onResume;
        _self = GCHandle.Alloc(this);
        unsafe
        {
            _parameters = (DeviceNotifySubscribeParameters*)NativeMemory.Alloc((nuint)sizeof(DeviceNotifySubscribeParameters));
            _parameters->Callback = &OnDeviceNotify;
            _parameters->Context = GCHandle.ToIntPtr(_self);
            LastError = (int)PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, (nint)_parameters, out _registration);
        }
    }

    /// <summary>注册返回 Win32 错误码，0 表示成功。</summary>
    public int LastError { get; }

    public bool IsRegistered => _registration != 0;

    [UnmanagedCallersOnly]
    private static uint OnDeviceNotify(nint context, uint type, nint setting)
    {
        try
        {
            if (GCHandle.FromIntPtr(context).Target is SuspendResumeNotification notification && !notification._disposed)
            {
                if (type == PbtApmSuspend) notification._onSuspend();
                else if (type is PbtApmResumeAutomatic or PbtApmResumeSuspend) notification._onResume();
            }
        }
        catch
        {
            // 回调穿越原生边界禁止抛异常。
        }
        return 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_registration != 0)
        {
            PowerUnregisterSuspendResumeNotification(_registration);
            _registration = 0;
        }
        unsafe
        {
            if (_parameters != null)
            {
                NativeMemory.Free(_parameters);
                _parameters = null;
            }
        }
        if (_self.IsAllocated) _self.Free();
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DeviceNotifySubscribeParameters
    {
        public delegate* unmanaged<nint, uint, nint, uint> Callback;
        public nint Context;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerRegisterSuspendResumeNotification(uint flags, nint recipient, out nint registrationHandle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerUnregisterSuspendResumeNotification(nint registrationHandle);
}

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
