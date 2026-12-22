using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.System.Variant;
using Windows.Win32.System.Wmi;

namespace TopLapRgb.Platform.Windows;

/// <summary>ACPI 按键事件源：按事件码订阅，回调在后台线程触发。</summary>
public interface IAcpiKeyEventSource
{
    IDisposable Subscribe(int code, Action<int> handler);
}

/// <summary>WMI ACPI ULong 事件监听：单后台任务阻塞等待，按订阅表分发，失败指数退避。</summary>
public sealed class WmiAcpiKeyEventSource : IAcpiKeyEventSource, IAsyncDisposable
{
    private const int NextEventTimeoutMs = 1000;
    private const int InitialBackoffMs = 2000;
    private const int MaxBackoffMs = 30000;
    private const int HealthySessionMs = 60000;

    private readonly Action<string>? _log;
    private readonly object _routeGate = new();
    private readonly Dictionary<int, List<Action<int>>> _routeMap = new();
    private volatile IReadOnlyDictionary<int, Action<int>[]> _routes = new Dictionary<int, Action<int>[]>();
    private readonly List<Action<int>> _rawHandlerList = new();
    private volatile Action<int>[] _rawHandlers = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly object _startGate = new();
    private Task? _task;
    private int _failureLogged;
    private int _disposed;

    public WmiAcpiKeyEventSource(Action<string>? log = null) => _log = log;

    internal bool Disposed => Volatile.Read(ref _disposed) != 0;

    public void Start()
    {
        lock (_startGate)
        {
            if (Volatile.Read(ref _disposed) != 0 || _task != null) return;
            _task = Task.Run(() => Run(_cts.Token));
        }
    }

    public IDisposable Subscribe(int code, Action<int> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_routeGate)
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(WmiAcpiKeyEventSource));
            if (!_routeMap.TryGetValue(code, out var handlers))
            {
                handlers = new List<Action<int>>();
                _routeMap[code] = handlers;
            }
            handlers.Add(handler);
            RebuildRoutes();
        }
        return new Subscription(this, code, handler);
    }

    /// <summary>订阅全部 ACPI 事件码（不按 code 过滤），异常隔离不影响路由分发。</summary>
    public IDisposable SubscribeRaw(Action<int> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_routeGate)
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(WmiAcpiKeyEventSource));
            _rawHandlerList.Add(handler);
            _rawHandlers = _rawHandlerList.ToArray();
        }
        return new RawSubscription(this, handler);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        Task? task;
        lock (_startGate)
        {
            task = _task;
            _task = null;
        }
        if (task != null)
        {
            try { await task.ConfigureAwait(false); }
            catch { }
        }
        lock (_routeGate)
        {
            _routeMap.Clear();
            _routes = new Dictionary<int, Action<int>[]>();
            _rawHandlerList.Clear();
            _rawHandlers = [];
        }
        _cts.Dispose();
    }

    private void Run(CancellationToken token)
    {
        int delayMs = InitialBackoffMs;
        HRESULT initHr = PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED);
        bool initialized = initHr.Succeeded;
        try
        {
            while (!token.IsCancellationRequested)
            {
                bool healthy = false;
                long started = Environment.TickCount64;
                using var session = new WmiEventSession();
                try
                {
                    if (session.TryOpen(out string error))
                    {
                        while (!token.IsCancellationRequested)
                        {
                            int result = session.WaitNext(NextEventTimeoutMs, out int code);
                            if (result < 0) break;
                            if (result == 0) continue;
                            delayMs = InitialBackoffMs;
                            Dispatch(code);
                        }
                        healthy = Environment.TickCount64 - started >= HealthySessionMs;
                    }
                    else if (Interlocked.Exchange(ref _failureLogged, 1) == 0)
                    {
                        _log?.Invoke("ACPI 事件监听不可用，已静默退避：" + error);
                    }
                }
                finally
                {
                    session.Dispose();
                }
                if (token.IsCancellationRequested) break;
                if (healthy) delayMs = InitialBackoffMs;
                if (token.WaitHandle.WaitOne(delayMs)) break;
                delayMs = Math.Min(delayMs * 2, MaxBackoffMs);
            }
        }
        finally
        {
            if (initialized) PInvoke.CoUninitialize();
        }
    }

    internal void Dispatch(int code)
    {
        foreach (var handler in _rawHandlers)
        {
            try { handler(code); }
            catch (Exception ex)
            {
                _log?.Invoke("ACPI 原始事件回调异常：" + ex.GetType().Name + " " + ex.Message);
            }
        }
        var routes = _routes;
        if (!routes.TryGetValue(code, out var handlers)) return;
        foreach (var handler in handlers)
        {
            try { handler(code); }
            catch (Exception ex)
            {
                _log?.Invoke("ACPI 热键回调异常：" + ex.GetType().Name + " " + ex.Message);
            }
        }
    }

    private void Unsubscribe(int code, Action<int> handler)
    {
        lock (_routeGate)
        {
            if (!_routeMap.TryGetValue(code, out var handlers)) return;
            if (!handlers.Remove(handler)) return;
            if (handlers.Count == 0) _routeMap.Remove(code);
            RebuildRoutes();
        }
    }

    private void UnsubscribeRaw(Action<int> handler)
    {
        lock (_routeGate)
        {
            if (!_rawHandlerList.Remove(handler)) return;
            _rawHandlers = _rawHandlerList.ToArray();
        }
    }

    private void RebuildRoutes()
    {
        var snapshot = new Dictionary<int, Action<int>[]>(_routeMap.Count);
        foreach (var kv in _routeMap) snapshot[kv.Key] = kv.Value.ToArray();
        _routes = snapshot;
    }

    private sealed class Subscription : IDisposable
    {
        private WmiAcpiKeyEventSource? _owner;
        private readonly int _code;
        private readonly Action<int> _handler;

        public Subscription(WmiAcpiKeyEventSource owner, int code, Action<int> handler)
        {
            _owner = owner;
            _code = code;
            _handler = handler;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Unsubscribe(_code, _handler);
        }
    }

    private sealed class RawSubscription : IDisposable
    {
        private WmiAcpiKeyEventSource? _owner;
        private readonly Action<int> _handler;

        public RawSubscription(WmiAcpiKeyEventSource owner, Action<int> handler)
        {
            _owner = owner;
            _handler = handler;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.UnsubscribeRaw(_handler);
        }
    }

    private sealed unsafe class WmiEventSession : IDisposable
    {
        private const int WbemSFalse = 1;
        private const int WbemSTimedOut = 0x00040004;

        private IWbemServices* _services;
        private IEnumWbemClassObject* _source;
        private int _disposed;

        public string LastError { get; private set; } = "";

        public bool TryOpen(out string error)
        {
            error = "";
            IWbemLocator* locator = null;
            IWbemServices* services = null;
            IEnumWbemClassObject* source = null;
            IntPtr resource = IntPtr.Zero;
            IntPtr language = IntPtr.Zero;
            IntPtr query = IntPtr.Zero;
            try
            {
                WmiNative.EnsureSecurity();
                HRESULT hr = PInvoke.CoCreateInstance(WmiNative.ClsidWbemLocator, null, CLSCTX.CLSCTX_INPROC_SERVER, out locator);
                if (hr.Failed || locator == null)
                {
                    error = $"创建 WbemLocator 失败 0x{hr.Value:X8}";
                    return false;
                }
                resource = Marshal.StringToBSTR(@"\\.\root\WMI");
                try
                {
                    locator->ConnectServer((BSTR)resource, default, default, default, 0, default, null, &services);
                }
                catch (Exception ex)
                {
                    error = $"连接 root\\WMI 失败 0x{ex.HResult:X8}";
                    return false;
                }
                if (services == null)
                {
                    error = "连接 root\\WMI 返回空接口";
                    return false;
                }
                HRESULT blanketHr = PInvoke.CoSetProxyBlanket((IUnknown*)services, 10, 0, null,
                    (RPC_C_AUTHN_LEVEL)3, (RPC_C_IMP_LEVEL)3, null, (EOLE_AUTHENTICATION_CAPABILITIES)0);
                if (blanketHr.Failed)
                {
                    error = $"设置 WMI 代理权限失败 0x{blanketHr.Value:X8}";
                    return false;
                }
                language = Marshal.StringToBSTR("WQL");
                query = Marshal.StringToBSTR("SELECT * FROM AcpiTest_EventULong");
                try
                {
                    services->ExecNotificationQuery((BSTR)language, (BSTR)query,
                        (WBEM_GENERIC_FLAG_TYPE)WmiNative.WbemForwardOnlyReturnImmediately, null, &source);
                }
                catch (Exception ex)
                {
                    error = $"订阅 AcpiTest_EventULong 失败 0x{ex.HResult:X8}";
                    return false;
                }
                if (source == null)
                {
                    error = "IEnumWbemClassObject 不可用";
                    return false;
                }
                _services = services;
                _source = source;
                services = null;
                source = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + " " + ex.Message;
                return false;
            }
            finally
            {
                if (query != IntPtr.Zero) Marshal.FreeBSTR(query);
                if (language != IntPtr.Zero) Marshal.FreeBSTR(language);
                if (resource != IntPtr.Zero) Marshal.FreeBSTR(resource);
                if (source != null) source->Release();
                if (services != null) services->Release();
                if (locator != null) locator->Release();
            }
        }

        public int WaitNext(int timeoutMs, out int code)
        {
            code = -1;
            var source = _source;
            if (source == null) return -1;
            IWbemClassObject* evt = null;
            uint returned = 0;
            HRESULT hr = source->Next(timeoutMs, 1, &evt, &returned);
            try
            {
                if (hr.Value == WbemSTimedOut) return 0;
                if (hr.Failed)
                {
                    LastError = $"IEnumWbemClassObject::Next 失败 0x{hr.Value:X8}";
                    return -1;
                }
                if (returned == 0 || evt == null) return hr.Value == WbemSFalse ? -1 : 0;
                VARIANT value = default;
                evt->Get("ULong", 0, ref value);
                try
                {
                    switch (value.vt)
                    {
                        case VARENUM.VT_BSTR:
                            if ((IntPtr)value.bstrVal != IntPtr.Zero && !int.TryParse(value.bstrVal.ToString(), out code))
                                code = -1;
                            break;
                        case VARENUM.VT_I2:
                            code = value.iVal;
                            break;
                        case VARENUM.VT_UI2:
                            code = value.uiVal;
                            break;
                        case VARENUM.VT_I4:
                        case VARENUM.VT_INT:
                            code = value.lVal;
                            break;
                        case VARENUM.VT_UI4:
                        case VARENUM.VT_UINT:
                            code = unchecked((int)value.ulVal);
                            break;
                        case VARENUM.VT_I8:
                            code = unchecked((int)value.llVal);
                            break;
                        case VARENUM.VT_UI8:
                            code = unchecked((int)value.ullVal);
                            break;
                        default:
                            return 0;
                    }
                }
                finally
                {
                    PInvoke.VariantClear(ref value);
                }
                return 1;
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + " " + ex.Message;
                return -1;
            }
            finally
            {
                if (evt != null) evt->Release();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            var source = _source;
            var services = _services;
            _source = null;
            _services = null;
            if (source != null) source->Release();
            if (services != null) services->Release();
        }
    }
}

internal static unsafe class WmiNative
{
    internal const int WbemForwardOnlyReturnImmediately = 48;
    internal static readonly Guid ClsidWbemLocator = new("4590F811-1D3A-11D0-891F-00AA004B2E24");
    private static int _securityInitialized;

    internal static void EnsureSecurity()
    {
        if (Interlocked.Exchange(ref _securityInitialized, 1) != 0) return;
        // 进程内只需一次；已调用过会返回 RPC_E_TOO_LATE，忽略即可。
        PInvoke.CoInitializeSecurity(default, -1, (SOLE_AUTHENTICATION_SERVICE*)null, null,
            (RPC_C_AUTHN_LEVEL)0, (RPC_C_IMP_LEVEL)3, null, (EOLE_AUTHENTICATION_CAPABILITIES)0, null);
    }
}
