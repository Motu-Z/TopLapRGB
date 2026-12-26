using System.Runtime.InteropServices;

namespace TopLapRgb.Platform.Windows;

/// <summary>可被提前唤醒的高精度等待器：用高分辨率可等待定时器按截止时间休眠，避免线程池与系统计时精度造成节拍漂移。</summary>
public sealed class PrecisionWaiter : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x1F0003;
    private const uint Infinite = 0xFFFFFFFF;

    private readonly IntPtr _timer;
    private readonly AutoResetEvent _wake = new(false);
    private readonly IntPtr[] _handles;
    private int _disposed;

    public PrecisionWaiter()
    {
        _timer = CreateTimer(highResolution: true);
        if (_timer == IntPtr.Zero) _timer = CreateTimer(highResolution: false);
        _handles = _timer != IntPtr.Zero
            ? [_timer, _wake.SafeWaitHandle.DangerousGetHandle()]
            : [_wake.SafeWaitHandle.DangerousGetHandle()];
    }

    public void Wake()
    {
        try { _wake.Set(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>等待指定时长；被唤醒或已取消时提前返回。返回 false 表示已取消。</summary>
    public bool Wait(TimeSpan delay, CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        if (delay <= TimeSpan.Zero) return true;
        if (_timer == IntPtr.Zero)
        {
            _wake.WaitOne(delay);
            return !token.IsCancellationRequested;
        }
        long due = -(long)Math.Round(delay.TotalMilliseconds * 10_000.0);
        if (due >= 0) due = -1;
        if (!SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
        {
            _wake.WaitOne(delay);
            return !token.IsCancellationRequested;
        }
        WaitForMultipleObjects((uint)_handles.Length, _handles, false, Infinite);
        return !token.IsCancellationRequested;
    }

    private static IntPtr CreateTimer(bool highResolution) =>
        CreateWaitableTimerExW(IntPtr.Zero, null, highResolution ? CreateWaitableTimerHighResolution : 0, TimerAllAccess);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_timer != IntPtr.Zero) CloseHandle(_timer);
        try { _wake.Dispose(); }
        catch (ObjectDisposedException) { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr lpTimerAttributes, string? lpTimerName, uint dwFlags, uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(IntPtr hTimer, ref long lpDueTime, int lPeriod,
        IntPtr pfnCompletionRoutine, IntPtr lpArgToCompletionRoutine, bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForMultipleObjects(uint nCount, IntPtr[] lpHandles, bool bWaitAll, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
