using System.Runtime.InteropServices;

namespace TopLapRgb.Platform.Windows;

public sealed class HidDeviceChangeMonitor : IDisposable
{
    private const uint WmDestroy = 0x0002;
    private const uint WmClose = 0x0010;
    private const uint WmTimer = 0x0113;
    private const uint WmDeviceChange = 0x0219;
    private const uint DbtDeviceArrival = 0x8000;
    private const uint DbtDevTypDeviceInterface = 0x0005;
    private const uint DeviceNotifyWindowHandle = 0x00000000;
    private const uint DebounceMilliseconds = 300;
    private const nuint TimerId = 1;
    private const int DeviceNameLength = 256;

    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly Guid HidInterfaceGuid = new("4d1e55b2-f16f-11cf-88cb-001111000030");
    private static readonly int DeviceNameOffset = Marshal.OffsetOf<DeviceBroadcastDeviceInterface>(nameof(DeviceBroadcastDeviceInterface.Name)).ToInt32();
    private static int _classSequence;

    private readonly object _gate = new();
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly ArrivalDebounceWindow _debounce = new(DebounceMilliseconds);
    private bool _pendingAny;
    private bool _pendingFiltered;
    private string _pendingPath = "";
    private Thread? _thread;
    private IntPtr _window;
    private IntPtr _notification;
    private WndProc? _proc;
    private volatile bool _started;
    private bool _disposed;

    /// <summary>通过 InterfacePathFilter 的设备到达事件。</summary>
    public event Action? DeviceArrived;

    /// <summary>任意 HID 接口到达事件（不受 InterfacePathFilter 限制），入参为接口路径（可能为空串）。</summary>
    public event Action<string>? InterfaceArrived;

    /// <summary>接口路径过滤谓词；返回 false 的设备到达通知被忽略，null 时不过滤。</summary>
    public Func<string, bool>? InterfacePathFilter { get; set; }

    public Action<string>? Log { get; set; }

    public string? LastError { get; private set; }

    internal IntPtr WindowHandle => _window;

    public bool Start()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_started) return true;
            _thread = new Thread(MessageLoop) { IsBackground = true, Name = "TopLapRgb.HidDeviceChange" };
            _thread.Start();
        }
        _ready.Wait(3000);
        return _started;
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            thread = _thread;
        }
        if (thread == null) return;
        _ready.Wait(3000);
        IntPtr window = _window;
        if (window != IntPtr.Zero) PostMessageW(window, WmClose, IntPtr.Zero, IntPtr.Zero);
        thread.Join(2000);
        if (thread.IsAlive && _window != IntPtr.Zero)
        {
            PostMessageW(_window, WmClose, IntPtr.Zero, IntPtr.Zero);
            thread.Join(1000);
        }
        _thread = null;
        _started = false;
    }

    private void MessageLoop()
    {
        string className = "TopLapRgbHidDeviceChange_" + Environment.ProcessId + "_" + Interlocked.Increment(ref _classSequence);
        IntPtr instance = GetModuleHandleW(null);
        try
        {
            _proc = WindowProc;
            var wc = new WndClassEx
            {
                cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = instance,
                lpszClassName = className,
            };
            RegisterClassExW(ref wc);
            _window = CreateWindowExW(0, className, "", 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, instance, IntPtr.Zero);
            if (_window == IntPtr.Zero)
            {
                LastError = "CreateWindowEx 失败 Win32 " + Marshal.GetLastWin32Error();
                return;
            }
            var filter = new DeviceBroadcastDeviceInterface
            {
                Size = (uint)Marshal.SizeOf<DeviceBroadcastDeviceInterface>(),
                DeviceType = DbtDevTypDeviceInterface,
                ClassGuid = HidInterfaceGuid,
                Name = "",
            };
            _notification = RegisterDeviceNotificationW(_window, ref filter, DeviceNotifyWindowHandle);
            if (_notification == IntPtr.Zero)
            {
                LastError = "RegisterDeviceNotification 失败 Win32 " + Marshal.GetLastWin32Error();
                return;
            }
            _started = true;
            _ready.Set();
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            _started = false;
            _ready.Set();
            CleanupNotification();
            if (_window != IntPtr.Zero)
            {
                DestroyWindow(_window);
                _window = IntPtr.Zero;
            }
            UnregisterClassW(className, instance);
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmDeviceChange)
        {
            if (wParam.ToInt64() == DbtDeviceArrival && IsInterfaceNotification(lParam)) OnDeviceArrival(hwnd, lParam);
            return IntPtr.Zero;
        }
        if (msg == WmTimer)
        {
            if ((nuint)wParam.ToInt64() == TimerId) OnDebounceTimer(hwnd);
            return IntPtr.Zero;
        }
        if (msg == WmClose)
        {
            CleanupNotification();
            DestroyWindow(hwnd);
            if (hwnd == _window) _window = IntPtr.Zero;
            return IntPtr.Zero;
        }
        if (msg == WmDestroy)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private static bool IsInterfaceNotification(IntPtr lParam)
    {
        if (lParam == IntPtr.Zero) return false;
        var header = Marshal.PtrToStructure<DeviceBroadcastHeader>(lParam);
        return header.DeviceType == DbtDevTypDeviceInterface;
    }

    internal bool AcceptInterfaceNotification(IntPtr lParam) => AcceptPath(ReadInterfacePath(lParam));

    private bool AcceptPath(string? path)
    {
        var filter = InterfacePathFilter;
        if (filter == null) return true;
        if (string.IsNullOrEmpty(path))
        {
            Log?.Invoke("设备到达通知缺少接口路径，按放行处理");
            return true;
        }
        try
        {
            if (filter(path)) return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke("设备路径过滤异常，按放行处理：" + ex.GetType().Name + " " + ex.Message);
            return true;
        }
        return false;
    }

    internal static string? ReadInterfacePath(IntPtr lParam)
    {
        // dbcc_name 为变长宽字符串，通知缓冲区按实际长度分配，不能按固定 256 字符结构体整体读取
        return Marshal.PtrToStringUni(IntPtr.Add(lParam, DeviceNameOffset));
    }

    private void OnDeviceArrival(IntPtr hwnd, IntPtr lParam)
    {
        string path = ReadInterfacePath(lParam) ?? "";
        bool accepted = AcceptPath(path);
        _pendingAny = true;
        if (accepted) _pendingFiltered = true;
        _pendingPath = path;
        _debounce.Record(Environment.TickCount64);
        SetTimer(hwnd, TimerId, DebounceMilliseconds, IntPtr.Zero);
    }

    private void OnDebounceTimer(IntPtr hwnd)
    {
        long remaining = _debounce.Remaining(Environment.TickCount64);
        if (remaining > 0)
        {
            SetTimer(hwnd, TimerId, (uint)remaining, IntPtr.Zero);
            return;
        }
        KillTimer(hwnd, TimerId);
        bool any = _pendingAny;
        bool filtered = _pendingFiltered;
        string path = _pendingPath;
        _pendingAny = false;
        _pendingFiltered = false;
        _pendingPath = "";
        if (filtered) RaiseDeviceArrived();
        if (any) RaiseInterfaceArrived(path);
    }

    private void RaiseDeviceArrived()
    {
        try { DeviceArrived?.Invoke(); }
        catch (Exception ex) { Log?.Invoke("设备到达处理异常：" + ex.GetType().Name + " " + ex.Message); }
    }

    private void RaiseInterfaceArrived(string path)
    {
        try { InterfaceArrived?.Invoke(path); }
        catch (Exception ex) { Log?.Invoke("设备到达处理异常：" + ex.GetType().Name + " " + ex.Message); }
    }

    private void CleanupNotification()
    {
        IntPtr notification = _notification;
        if (notification == IntPtr.Zero) return;
        _notification = IntPtr.Zero;
        UnregisterDeviceNotification(notification);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceBroadcastHeader
    {
        public uint Size;
        public uint DeviceType;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DeviceBroadcastDeviceInterface
    {
        public uint Size;
        public uint DeviceType;
        public uint Reserved;
        public Guid ClassGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = DeviceNameLength)]
        public string? Name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassEx wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string className, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotificationW(IntPtr recipient, ref DeviceBroadcastDeviceInterface filter, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterDeviceNotification(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nuint SetTimer(IntPtr hwnd, nuint eventId, uint elapse, IntPtr timerFunc);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool KillTimer(IntPtr hwnd, nuint eventId);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg msg, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref Msg msg);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);
}

internal sealed class ArrivalDebounceWindow(long windowMilliseconds)
{
    private readonly long _windowMilliseconds = Math.Max(0, windowMilliseconds);
    private long _lastEventMilliseconds;

    public void Record(long nowMilliseconds) => _lastEventMilliseconds = nowMilliseconds;

    public long Remaining(long nowMilliseconds)
    {
        long elapsed = nowMilliseconds - _lastEventMilliseconds;
        return elapsed >= _windowMilliseconds ? 0 : _windowMilliseconds - elapsed;
    }
}
