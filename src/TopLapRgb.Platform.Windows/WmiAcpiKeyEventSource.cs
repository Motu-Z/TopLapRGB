using System.Runtime.InteropServices;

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
    private const int WbemForwardOnlyReturnImmediately = 48;

    private readonly Action<string>? _log;
    private readonly object _routeGate = new();
    private readonly Dictionary<int, List<Action<int>>> _routeMap = new();
    private volatile IReadOnlyDictionary<int, Action<int>[]> _routes = new Dictionary<int, Action<int>[]>();
    private readonly List<Action<int>> _rawHandlerList = new();
    private volatile Action<int>[] _rawHandlers = [];
    private readonly CancellationTokenSource _cts = new();
    private Task? _task;
    private int _failureLogged;
    private int _disposed;

    public WmiAcpiKeyEventSource(Action<string>? log = null) => _log = log;

    internal bool Disposed => Volatile.Read(ref _disposed) != 0;

    public void Start()
    {
        if (_task != null) return;
        _task = Task.Run(() => Run(_cts.Token));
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
        var task = _task;
        _task = null;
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
        while (!token.IsCancellationRequested)
        {
            bool healthy = false;
            long started = Environment.TickCount64;
            var session = new WmiEventSession();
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

    private sealed class WmiEventSession : IDisposable
    {
        private object? _locator;
        private object? _services;
        private object? _source;

        public bool TryOpen(out string error)
        {
            error = "";
            try
            {
                var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
                if (type == null)
                {
                    error = "WbemScripting 不可用";
                    return false;
                }
                _locator = Activator.CreateInstance(type);
                if (_locator == null)
                {
                    error = "创建 SWbemLocator 失败";
                    return false;
                }
                dynamic locator = _locator!;
                _services = locator.ConnectServer(".", "root\\WMI");
                dynamic services = _services!;
                _source = services.ExecNotificationQuery("SELECT * FROM AcpiTest_EventULong", "WQL", WbemForwardOnlyReturnImmediately);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + " " + ex.Message;
                Dispose();
                return false;
            }
        }

        public int WaitNext(int timeoutMs, out int code)
        {
            code = -1;
            object? evt = null;
            object? props = null;
            object? prop = null;
            try
            {
                dynamic source = _source!;
                evt = source.NextEvent(timeoutMs);
                if (evt == null) return 0;
                dynamic evtDyn = evt;
                props = evtDyn.Properties_;
                dynamic propsDyn = props;
                prop = propsDyn.Item("ULong");
                dynamic propDyn = prop;
                code = Convert.ToInt32(propDyn.Value);
                return 1;
            }
            catch (COMException ex) when (ex.ErrorCode == unchecked((int)0x80043001))
            {
                return 0;
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + " " + ex.Message;
                return -1;
            }
            finally
            {
                Release(prop);
                Release(props);
                Release(evt);
            }
        }

        public string LastError { get; private set; } = "";

        public void Dispose()
        {
            Release(_source);
            Release(_services);
            Release(_locator);
            _source = null;
            _services = null;
            _locator = null;
        }

        private static void Release(object? comObject)
        {
            if (comObject == null) return;
            try { Marshal.ReleaseComObject(comObject); }
            catch { }
        }
    }
}
