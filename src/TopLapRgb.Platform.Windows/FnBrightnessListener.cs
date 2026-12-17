using System.Runtime.InteropServices;

namespace TopLapRgb.Platform.Windows;

/// <summary>监听 WMI ACPI 亮度热键事件（0xB1 降 / 0xB2 升）：单后台任务阻塞等待，失败指数退避。</summary>
public sealed class FnBrightnessListener : IAsyncDisposable
{
    public const int BrightnessDownCode = 0xB1;
    public const int BrightnessUpCode = 0xB2;

    private const int NextEventTimeoutMs = 1000;
    private const int InitialBackoffMs = 2000;
    private const int MaxBackoffMs = 30000;
    private const int HealthySessionMs = 60000;
    private const int WbemForwardOnlyReturnImmediately = 48;

    private readonly Action<string>? _log;
    private readonly CancellationTokenSource _cts = new();
    private Task? _task;
    private int _failureLogged;
    private int _disposed;

    public FnBrightnessListener(Action<string>? log = null) => _log = log;

    public event Action<int>? ScanCode;

    public void Start()
    {
        if (_task != null) return;
        _task = Task.Run(() => Run(_cts.Token));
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
        _cts.Dispose();
    }

    /// <summary>按 25% 档位计算下一档亮度（0..100）。</summary>
    public static int NextBrightnessPercent(int currentPercent, int scanCode)
    {
        int current = Math.Clamp(currentPercent, 0, 100);
        if (scanCode == BrightnessDownCode) return current <= 0 ? 0 : ((current - 1) / 25) * 25;
        if (scanCode == BrightnessUpCode) return current >= 100 ? 100 : ((current / 25) + 1) * 25;
        return current;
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
                        if (code == BrightnessDownCode || code == BrightnessUpCode) ScanCode?.Invoke(code);
                    }
                    healthy = Environment.TickCount64 - started >= HealthySessionMs;
                }
                else if (Interlocked.Exchange(ref _failureLogged, 1) == 0)
                {
                    _log?.Invoke("Fn 亮度事件监听不可用，已静默退避：" + error);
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
