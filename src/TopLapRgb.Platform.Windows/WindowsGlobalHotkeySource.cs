using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace TopLapRgb.Platform.Windows;

/// <summary>全局热键事件源：按修饰键与虚拟键注册，回调在消息线程触发；注册冲突返回 null。</summary>
public interface IGlobalHotkeySource
{
    void Start();
    IDisposable? Subscribe(int modifiers, int virtualKey, Action handler);
}

/// <summary>Win32 RegisterHotKey 实现：专用线程承载隐藏消息窗口，注册与退订在该线程执行。</summary>
public sealed class Win32GlobalHotkeySource : IGlobalHotkeySource, IAsyncDisposable
{
    private const uint ModNoRepeat = 0x4000;
    private const int ErrorHotkeyAlreadyRegistered = 1409;
    private const int WmHotkey = 0x0312;
    private const int WmRunPending = 0x8001; // WM_APP + 1
    private const int MaxHotkeyId = 0xBFFF;
    private const int StartTimeoutMs = 5000;
    private const int LoopCallTimeoutMs = 5000;
    private const int ThreadJoinTimeoutMs = 3000;
    private static readonly IntPtr HwndMessage = new(-3);

    private readonly Action<string>? _log;
    private readonly object _startGate = new();
    private readonly ConcurrentQueue<PendingWork> _pending = new();
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly Dictionary<int, Action> _handlers = new(); // 仅消息线程访问
    private readonly WndProcDelegate _wndProc;
    private readonly string _className = "TopLapRgbGlobalHotkey_" + Guid.NewGuid().ToString("N");
    private Thread? _thread;
    private int _threadId;
    private IntPtr _hwnd;
    private IntPtr _hInstance;
    private bool _started;
    private int _nextHotkeyId = 1;
    private int _disposed;

    public Win32GlobalHotkeySource(Action<string>? log = null)
    {
        _log = log;
        _wndProc = WndProc;
    }

    public void Start()
    {
        lock (_startGate)
        {
            if (_started || Volatile.Read(ref _disposed) != 0) return;
            _started = true;
            _thread = new Thread(Run) { IsBackground = true, Name = "TopLapRgb.GlobalHotkey" };
            _thread.Start();
        }
        if (!_ready.Wait(StartTimeoutMs)) _log?.Invoke("全局热键消息线程启动超时");
    }

    public IDisposable? Subscribe(int modifiers, int virtualKey, Action handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (Volatile.Read(ref _disposed) != 0 || _hwnd == IntPtr.Zero)
        {
            _log?.Invoke($"全局热键源未启动，跳过绑定（modifiers={modifiers}，vk={virtualKey}）");
            return null;
        }
        int id = 0;
        bool registered = false;
        bool ran = RunOnLoop(() =>
        {
            if (_nextHotkeyId > MaxHotkeyId)
            {
                _log?.Invoke("全局热键注册数量超出上限，已跳过");
                return;
            }
            id = _nextHotkeyId++;
            if (RegisterHotKey(_hwnd, id, (uint)(modifiers | ModNoRepeat), (uint)virtualKey))
            {
                _handlers[id] = handler;
                registered = true;
                return;
            }
            int error = Marshal.GetLastWin32Error();
            string reason = error == ErrorHotkeyAlreadyRegistered ? "已被其他程序或系统占用" : "注册失败";
            _log?.Invoke($"全局热键{reason}（modifiers={modifiers}，vk={virtualKey}，错误码={error}）");
        });
        if (!ran || !registered) return null;
        return new Subscription(this, id);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Thread? thread;
        lock (_startGate)
        {
            thread = _thread;
        }
        if (thread == null) return;
        bool onLoopThread = Environment.CurrentManagedThreadId == _threadId;
        if (!onLoopThread) _ready.Wait(StartTimeoutMs);
        RunOnLoop(() =>
        {
            foreach (int id in _handlers.Keys.ToArray()) UnregisterHotKey(_hwnd, id);
            _handlers.Clear();
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
            PostQuitMessage(0);
        });
        if (!onLoopThread)
        {
            bool exited = await Task.Run(() => thread.Join(ThreadJoinTimeoutMs)).ConfigureAwait(false);
            if (!exited) _log?.Invoke("全局热键消息线程退出超时");
        }
    }

    private void Unsubscribe(int id)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        RunOnLoop(() =>
        {
            if (!_handlers.Remove(id)) return;
            if (_hwnd != IntPtr.Zero) UnregisterHotKey(_hwnd, id);
        });
    }

    private void Run()
    {
        _threadId = Environment.CurrentManagedThreadId;
        bool readySignaled = false;
        try
        {
            _hInstance = GetModuleHandleW(null);
            var windowClass = new WndClassEx
            {
                Size = (uint)Marshal.SizeOf<WndClassEx>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                Instance = _hInstance,
                ClassName = _className,
            };
            if (RegisterClassExW(ref windowClass) == 0)
            {
                _log?.Invoke("全局热键窗口类注册失败，错误码=" + Marshal.GetLastWin32Error());
                return;
            }
            IntPtr hwnd = CreateWindowExW(0, _className, "", 0, 0, 0, 0, 0, HwndMessage, IntPtr.Zero, _hInstance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                _log?.Invoke("全局热键隐藏窗口创建失败，错误码=" + Marshal.GetLastWin32Error());
                return;
            }
            _hwnd = hwnd;
            _ready.Set();
            readySignaled = true;
            while (GetMessageW(out Msg msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.Message == WmHotkey)
                {
                    Dispatch(msg.WParam.ToInt32());
                    continue;
                }
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception ex)
        {
            _log?.Invoke("全局热键消息线程异常：" + ex.GetType().Name + " " + ex.Message);
        }
        finally
        {
            foreach (int id in _handlers.Keys.ToArray()) UnregisterHotKey(_hwnd, id);
            _handlers.Clear();
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
            if (_hInstance != IntPtr.Zero) UnregisterClassW(_className, _hInstance);
            if (!readySignaled) _ready.Set();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == WmRunPending)
        {
            DrainPending();
            return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private void Dispatch(int id)
    {
        if (!_handlers.TryGetValue(id, out var handler)) return;
        try { handler(); }
        catch (Exception ex)
        {
            _log?.Invoke("全局热键回调异常：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private bool RunOnLoop(Action work)
    {
        if (_hwnd == IntPtr.Zero) return false;
        if (Environment.CurrentManagedThreadId == _threadId)
        {
            work();
            return true;
        }
        var item = new PendingWork(work);
        _pending.Enqueue(item);
        if (!PostMessageW(_hwnd, WmRunPending, IntPtr.Zero, IntPtr.Zero))
        {
            item.TryAbandon();
            return false;
        }
        if (!item.Done.Wait(LoopCallTimeoutMs))
        {
            _log?.Invoke("全局热键消息线程响应超时");
            item.TryAbandon();
            return false;
        }
        if (item.Error != null)
        {
            _log?.Invoke("全局热键操作异常：" + item.Error.GetType().Name + " " + item.Error.Message);
            return false;
        }
        return true;
    }

    private void DrainPending()
    {
        while (_pending.TryDequeue(out var item))
        {
            if (!item.TryClaim()) continue;
            try { item.Work(); }
            catch (Exception ex) { item.Error = ex; }
            finally { item.Done.Set(); }
        }
    }

    private sealed class PendingWork
    {
        private int _state; // 0 待执行，1 已认领，2 已放弃
        public PendingWork(Action work) => Work = work;
        public Action Work { get; }
        public ManualResetEventSlim Done { get; } = new(false);
        public Exception? Error { get; set; }
        public bool TryClaim() => Interlocked.CompareExchange(ref _state, 1, 0) == 0;
        public bool TryAbandon()
        {
            if (Interlocked.CompareExchange(ref _state, 2, 0) != 0) return false;
            Done.Dispose();
            return true;
        }
    }

    private sealed class Subscription : IDisposable
    {
        private Win32GlobalHotkeySource? _owner;
        private readonly int _id;

        public Subscription(Win32GlobalHotkeySource owner, int id)
        {
            _owner = owner;
            _id = id;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Unsubscribe(_id);
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size;
        public uint Style;
        public IntPtr WndProc;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PointX;
        public int PointY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WndClassEx windowClass);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClassW(string className, IntPtr instance);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMessageW(out Msg message, IntPtr hWnd, uint filterMin, uint filterMax);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DispatchMessageW(ref Msg message);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);
}
