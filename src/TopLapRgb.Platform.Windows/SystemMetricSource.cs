using System.Runtime.InteropServices;
using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

/// <summary>轻量系统指标源；仅在启用规则或速览期间按需读取，不持有后台线程。</summary>
public interface ISystemMetricSource
{
    bool TryRead(SystemMetric metric, out double value);
}

/// <summary>Windows 原生指标：电源状态、系统时间差分 CPU、物理内存占用。无第三方依赖。</summary>
public sealed class WindowsSystemMetricSource : ISystemMetricSource
{
    private readonly object _gate = new();
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuSample;

    public bool TryRead(SystemMetric metric, out double value)
    {
        value = 0;
        return metric switch
        {
            SystemMetric.Battery => TryReadBattery(out value),
            SystemMetric.Cpu => TryReadCpu(out value),
            SystemMetric.Memory => TryReadMemory(out value),
            _ => false,
        };
    }

    private static bool TryReadBattery(out double value)
    {
        value = 0;
        if (!GetSystemPowerStatus(out var status)) return false;
        if ((status.BatteryFlag & 0x80) != 0 || status.BatteryFlag == 255) return false;
        if (status.BatteryLifePercent > 100) return false;
        value = status.BatteryLifePercent;
        return true;
    }

    private bool TryReadCpu(out double value)
    {
        value = 0;
        if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime)) return false;
        ulong idle = ToUInt64(idleTime);
        ulong kernel = ToUInt64(kernelTime);
        ulong user = ToUInt64(userTime);
        lock (_gate)
        {
            if (!_hasCpuSample)
            {
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
                _hasCpuSample = true;
                return false;
            }
            ulong idleDelta = idle >= _prevIdle ? idle - _prevIdle : 0;
            ulong kernelDelta = kernel >= _prevKernel ? kernel - _prevKernel : 0;
            ulong userDelta = user >= _prevUser ? user - _prevUser : 0;
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            // kernel 时间包含 idle，总时间为 kernel + user。
            ulong total = kernelDelta + userDelta;
            if (total == 0) return false;
            ulong busy = total > idleDelta ? total - idleDelta : 0;
            value = Math.Clamp(100.0 * busy / total, 0.0, 100.0);
            return true;
        }
    }

    private static bool TryReadMemory(out double value)
    {
        value = 0;
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status)) return false;
        value = Math.Clamp((double)status.MemoryLoad, 0.0, 100.0);
        return true;
    }

    private static ulong ToUInt64(FileTime time) => ((ulong)time.High << 32) | time.Low;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    [DllImport("kernel32.dll", EntryPoint = "GlobalMemoryStatusEx")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
