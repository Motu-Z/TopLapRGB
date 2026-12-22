using System.Runtime.InteropServices;
using TopLapRgb.Core;

namespace TopLapRgb.Platform.Windows;

public sealed class RawInputKeyboard : IDisposable, IInputDeviceStatus
{
    private const int WmInput = 0x00FF;
    private const int WmDestroy = 0x0002;
    private const int WmClose = 0x0010;
    private const uint RidInput = 0x10000003;
    private const uint RiKeyBreak = 0x0001;
    private const uint RiKeyE0 = 0x0002;
    private const uint RiKeyE1 = 0x0004;
    private const uint RidevInputSink = 0x00000100;
    private const ushort UsagePageGenericDesktop = 0x01;
    private const ushort UsageKeyboard = 0x06;

    private static readonly IntPtr HwndMessage = new(-3);
    private static int _classSequence;
    private readonly LayoutResolver _resolver;
    private readonly object _pressedLock = new();
    private readonly object _lifecycleLock = new();
    private readonly HashSet<int> _pressed = new();
    private readonly ManualResetEventSlim _ready = new(false);
    private Thread? _thread;
    private IntPtr _window;
    private volatile bool _e1PausePending;
    private volatile bool _started;
    private volatile bool _disposed;
    private volatile bool _listenerAlive;
    private WndProc? _proc;

    public RawInputKeyboard(KeyboardLayout layout) => _resolver = new LayoutResolver(layout);

    public event Action<int, bool>? KeyChanged;
    public event Action<int, bool, ushort, bool, bool>? RawKeyEvent;

    public string? LastError { get; private set; }
    public bool IsListenerAlive => _listenerAlive;
    /// <summary>系统键盘类 RawInput 设备数；监听线程失效或查询失败时为 0，宿主据此禁止空闲熄灯。</summary>
    public unsafe int InputDeviceCount
    {
        get
        {
            if (!_listenerAlive) return 0;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint required = 0;
                if (GetRawInputDeviceList((RawInputDeviceList*)null, ref required, (uint)sizeof(RawInputDeviceList)) == uint.MaxValue)
                    return 0;
                if (required == 0) return 0;
                var devices = new RawInputDeviceList[(int)required];
                uint count = required;
                fixed (RawInputDeviceList* p = devices)
                {
                    if (GetRawInputDeviceList(p, ref count, (uint)sizeof(RawInputDeviceList)) == uint.MaxValue)
                    {
                        if (Marshal.GetLastWin32Error() == 122) continue; // ERROR_INSUFFICIENT_BUFFER：热插拔后重试
                        return 0;
                    }
                }
                int total = (int)Math.Min(count, required);
                int keyboards = 0;
                for (int i = 0; i < total; i++)
                    if (devices[i].dwType == 1) keyboards++;
                return keyboards;
            }
            return 0;
        }
    }

    public bool Start()
    {
        lock (_lifecycleLock)
        {
            if (_started) return true;
            if (_thread is { IsAlive: true }) return false;
            _disposed = false;
            _thread = null;
            _started = false;
            LastError = null;
            _ready.Reset();
            var thread = new Thread(MessageLoop) { IsBackground = true, Name = "TopLapRgb.RawInput" };
            _thread = thread;
            thread.Start();
        }
        _ready.Wait(3000);
        return _started;
    }

    public void ClearPressed()
    {
        lock (_pressedLock)
        {
            _pressed.Clear();
            _e1PausePending = false;
        }
    }

    public void Dispose()
    {
        Thread? thread;
        IntPtr window;
        lock (_lifecycleLock)
        {
            _disposed = true;
            thread = _thread;
            window = _window;
        }
        if (thread != null)
        {
            if (window != IntPtr.Zero) PostMessageW(window, WmClose, IntPtr.Zero, IntPtr.Zero);
            bool exited = thread == Thread.CurrentThread || thread.Join(1000);
            lock (_lifecycleLock)
            {
                if (exited && ReferenceEquals(_thread, thread)) _thread = null;
                _started = false;
            }
        }
        ClearPressed();
    }

    private void MessageLoop()
    {
        string className = "TopLapRgbRawInput_" + Environment.ProcessId + "_" + Interlocked.Increment(ref _classSequence);
        IntPtr instance = GetModuleHandleW(null);
        bool registered = false;
        try
        {
            if (_disposed) return;
            _proc = WindowProc;
            var wc = new WndClassEx
            {
                cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = instance,
                lpszClassName = className,
            };
            if (RegisterClassExW(ref wc) == 0)
            {
                LastError = "RegisterClassExW 失败 Win32 " + Marshal.GetLastWin32Error();
                return;
            }
            registered = true;
            var created = CreateWindowExW(0, className, "", 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, instance, IntPtr.Zero);
            if (created == IntPtr.Zero)
            {
                LastError = "CreateWindowEx 失败 Win32 " + Marshal.GetLastWin32Error();
                return;
            }
            bool rejected = false;
            lock (_lifecycleLock)
            {
                if (_disposed) rejected = true;
                else _window = created;
            }
            if (rejected)
            {
                DestroyWindow(created);
                return;
            }
            var devices = new[]
            {
                new RawInputDevice
                {
                    usUsagePage = UsagePageGenericDesktop,
                    usUsage = UsageKeyboard,
                    dwFlags = RidevInputSink,
                    hwndTarget = created,
                },
            };
            if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RawInputDevice>()))
            {
                LastError = "RegisterRawInputDevices 失败 Win32 " + Marshal.GetLastWin32Error();
                return;
            }
            if (_disposed) return;
            _started = true;
            _listenerAlive = true;
            _ready.Set();
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
            GC.KeepAlive(this);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            _started = false;
            _listenerAlive = false;
            IntPtr window;
            lock (_lifecycleLock)
            {
                window = _window;
                _window = IntPtr.Zero;
            }
            if (window != IntPtr.Zero) DestroyWindow(window);
            if (registered) UnregisterClassW(className, instance);
            _ready.Set();
        }
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmInput) HandleRawInput(lParam);
        if (msg == WmDestroy) PostQuitMessage(0);
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private unsafe void HandleRawInput(IntPtr lParam)
    {
        int size = 0;
        GetRawInputData(lParam, RidInput, IntPtr.Zero, ref size, (uint)Marshal.SizeOf<RawInputHeader>());
        if (size <= 0 || size > 256 || size < sizeof(RawInput)) return;
        byte* buffer = stackalloc byte[256];
        uint read = (uint)size;
        if (GetRawInputData(lParam, RidInput, buffer, ref read, (uint)Marshal.SizeOf<RawInputHeader>()) != read) return;
        if (read < (uint)sizeof(RawInput)) return;
        var raw = *(RawInput*)buffer;
        if (raw.header.dwType != 1) return;
        var kb = raw.keyboard;
        bool up = (kb.Flags & RiKeyBreak) != 0;
        bool extended = (kb.Flags & RiKeyE0) != 0;
        bool e1 = (kb.Flags & RiKeyE1) != 0;
        HandleRawKeyPacket(kb.VKey, extended, kb.MakeCode, up, e1);
    }

    internal static int MakePressKey(ushort makeCode, bool extended, bool pause = false) =>
        (makeCode & 0xFFFF) | (extended ? 1 << 16 : 0) | (pause ? 1 << 17 : 0);

    internal void HandleRawKeyPacket(int vk, bool extended, ushort makeCode, bool up, bool e1 = false)
    {
        if (e1)
        {
            if (!extended && makeCode == 0x1D)
            {
                _e1PausePending = true;
                return;
            }
            if (_e1PausePending && !extended && makeCode == 0x45)
            {
                _e1PausePending = false;
                HandleKeyEvent(vk, false, 0x45, up, pause: true);
                return;
            }
            _e1PausePending = false;
            return;
        }
        if (_e1PausePending)
        {
            _e1PausePending = false;
            if (!extended && makeCode == 0x45)
            {
                HandleKeyEvent(vk, false, 0x45, up, pause: true);
                return;
            }
        }
        // 过滤伪包放在 E1 状态机之后，避免误吞 Pause 首包。
        if (vk == 0xFF) return;
        HandleKeyEvent(vk, extended, makeCode, up);
    }

    internal void HandleKeyEvent(int vk, bool extended, ushort makeCode, bool up, bool pause = false)
    {
        int key = MakePressKey(makeCode, extended, pause);
        if (up)
        {
            bool removed;
            lock (_pressedLock)
            {
                removed = _pressed.Remove(key);
                if (!removed && !pause)
                {
                    key = MakePressKey(makeCode, extended, pause: true);
                    removed = _pressed.Remove(key);
                    if (removed) pause = true;
                }
            }
            if (removed)
            {
                RawKeyEvent?.Invoke(vk, extended, makeCode, true, pause);
                if (_resolver.TryResolve(extended, makeCode, pause, out int led))
                    KeyChanged?.Invoke(led, false);
            }
            return;
        }
        bool added;
        lock (_pressedLock) added = _pressed.Add(key);
        if (!added) return;
        RawKeyEvent?.Invoke(vk, extended, makeCode, false, pause);
        if (_resolver.TryResolve(extended, makeCode, pause, out int index))
            KeyChanged?.Invoke(index, true);
    }

    private sealed class LayoutResolver(KeyboardLayout layout)
    {
        public bool TryResolve(bool extended, ushort makeCode, bool pause, out int ledIndex) =>
            WindowsKeyResolver.TryResolveLedIndex(layout, makeCode, extended, out ledIndex, pause);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDeviceList
    {
        public IntPtr hDevice;
        public uint dwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInput
    {
        public RawInputHeader header;
        public RawKeyboard keyboard;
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
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr rawInput, uint command, IntPtr data, ref int size, uint headerSize);

    [DllImport("user32.dll")]
    private static extern unsafe uint GetRawInputData(IntPtr rawInput, uint command, byte* data, ref uint size, uint headerSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern unsafe uint GetRawInputDeviceList(RawInputDeviceList* pRawInputDeviceList, ref uint puiNumDevices, uint cbSize);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg msg, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref Msg msg);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);
}
