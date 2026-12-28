using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TopLapRgb.Core;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed class TopLapRgbServerOptions
{
    public required LightingStateDocument State { get; init; }
    public IReadOnlyList<RuntimeDeviceOptions> Devices { get; init; } = [];
    public IAudioSpectrumSource? Audio { get; init; }
    public IScreenSampleSource? Screen { get; init; }
    public string? ScreenBackend { get; init; }
    public ITelemetryProvider? Telemetry { get; init; }
    public SystemPowerStatusMonitor? Power { get; init; }
    public GlobalIdleMonitor? Idle { get; init; }
    public RawInputKeyboard? RawInput { get; init; }
    public IAcpiKeyEventSource? AcpiKeyEvents { get; init; }
    public IReadOnlyList<int>? AcpiKeys { get; init; }
    public HotkeyConfig? Hotkeys { get; init; }
    public Action<HotkeyConfig>? HotkeysChanged { get; init; }
    public Func<ILightingDevice, HardwareRecoveryResult?>? HardwareRecoverer { get; init; }
    public Func<string?, IReadOnlyList<RuntimeDeviceOptions>>? DeviceDiscoverer { get; init; }
    public Func<string, bool>? InterfacePathFilter { get; init; }
    /// <summary>已检测到但未被任何驱动适配的外接 HID 键盘（仅信息展示，不参与运行时设备槽）。</summary>
    public Func<IReadOnlyList<UnadaptedHidDevice>>? UnadaptedDevices { get; init; }
    public Action<LightingStateDocument>? StateChanged { get; init; }
    public Func<LightingStateDocument, CancellationToken, Task>? StatePersistAsync { get; init; }
    public Action<string>? Log { get; init; }
    public Action<string>? LogLevelChanged { get; init; }
    /// <summary>日志目录（“打开日志目录”宿主操作使用）；为空时接口返回明确失败。</summary>
    public string? LogDirectory { get; init; }
    /// <summary>打开目录的宿主操作注入点；未注入时调用 explorer.exe。</summary>
    public Func<string, bool>? OpenDirectory { get; init; }
    /// <summary>登录自启动状态查询（独立版注入）；与 SetStartup 任一为空时接口返回未支持。</summary>
    public Func<bool>? StartupEnabled { get; init; }
    /// <summary>登录自启动开关（独立版注入，返回是否设置成功）。</summary>
    public Func<bool, bool>? SetStartup { get; init; }
    public string? Token { get; init; }
    public int PreferredPort { get; init; }
    public bool ServeEmbeddedUi { get; init; } = true;
}

/// <summary>未适配的外接 HID 键盘信息（VID/PID 为原始 USB 标识）。</summary>
public sealed record UnadaptedHidDevice(string Name, ushort VendorId, ushort ProductId);

/// <summary>进程内 127.0.0.1 HTTP + WebSocket 控制台宿主（基于 TcpListener），薄适配 TopLapRgbRuntime。</summary>
public sealed partial class TopLapRgbServer : IAsyncDisposable
{
    private const string ResourcePrefix = "TopLapRgb.Host.wwwroot.";
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const int MaxStateBodyBytes = 256 * 1024;
    private const int MaxControlBodyBytes = 16 * 1024;
    private const int MaxHeaderBytes = 16 * 1024;
    private const int HeaderReadTimeoutMs = 5000;
    private const int BodyReadTimeoutMs = 10000;
    private const int SendTimeoutMs = 5000;
    private const int CloseTimeoutMs = 2000;
    private const int ShutdownGraceMs = 500;
    private const int ConnectionDrainTimeoutMs = 2000;
    private const int AutoPortMin = 18000;
    private const int AutoPortMax = 48000;
    private const int AutoPortProbeAttempts = 8;
    private const string JsonContentType = "application/json; charset=utf-8";
    private const string HtmlContentType = "text/html; charset=utf-8";
    private const long UnadaptedRefreshIntervalMs = 2000;

    private static readonly Lazy<Dictionary<string, string>> ResourceMap = new(BuildResourceMap);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly byte[] HeaderTerminator = "\r\n\r\n"u8.ToArray();

    private readonly TopLapRgbRuntime _runtime;
    private readonly TopLapRgbServerOptions _options;
    private readonly string _token;
    private readonly byte[] _tokenBytes;
    private readonly Action<string>? _log;
    private readonly bool _serveUi;
    private readonly List<WsClient> _clients = new();
    private readonly ConcurrentDictionary<Task, byte> _connections = new();
    private readonly object _gate = new();
    private readonly object _unadaptedGate = new();
    private UnadaptedDevicePayload[]? _unadaptedCache;
    private long _unadaptedFetchedAtMs;
    private int _topologyEpoch;
    private int[] _deviceLedCounts = [];
    private RgbColor[][] _latestFrames = [];
    private bool[] _hasLatestFrames = [];
    private TcpListener? _listener;
    private CancellationTokenSource? _serverCts;
    private Task? _acceptTask;
    private HidDeviceChangeMonitor? _deviceChanges;
    private string _url = "";
    private int _port;
    private bool _portFallback;
    private int _clientCount;
    private bool _stopping;

    public TopLapRgbServer(TopLapRgbServerOptions options)
    {
        _options = options;
        _token = string.IsNullOrWhiteSpace(options.Token)
            ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16))
            : options.Token;
        _tokenBytes = Encoding.UTF8.GetBytes(_token);
        _log = options.Log;
        _serveUi = options.ServeEmbeddedUi;
        _runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            State = options.State,
            Devices = options.Devices,
            Audio = options.Audio,
            Screen = options.Screen,
            Telemetry = options.Telemetry,
            Power = options.Power,
            Idle = options.Idle,
            RawInput = options.RawInput,
            AcpiKeyEvents = options.AcpiKeyEvents,
            AcpiKeys = options.AcpiKeys,
            Hotkeys = options.Hotkeys,
            Log = Report,
            LogLevelChanged = options.LogLevelChanged,
            FrameDemand = () => Volatile.Read(ref _clientCount) > 0,
            HardwareRecoverer = options.HardwareRecoverer,
            DeviceDiscoverer = options.DeviceDiscoverer,
            StatePersistAsync = options.StatePersistAsync,
        });
        _runtime.FrameRendered += OnFrameRendered;
        _runtime.StateDirty += OnStateDirty;
        _runtime.CalibrationChanged += OnCalibrationChanged;
        _runtime.DevicesChanged += OnDevicesChanged;
        _runtime.DeviceStateChanged += OnDeviceStateChanged;
        _runtime.NativeRequestChanged += OnNativeRequestChanged;
        _runtime.Log += OnRuntimeLog;
        if (options.StateChanged != null) _runtime.StateChanged += options.StateChanged;
        var views = _runtime.GetDeviceViews();
        _topologyEpoch = _runtime.TopologyEpoch;
        _deviceLedCounts = views.Select(v => v.Layout.Leds.Length).ToArray();
        _latestFrames = new RgbColor[_deviceLedCounts.Length][];
        _hasLatestFrames = new bool[_deviceLedCounts.Length];
        for (int i = 0; i < _deviceLedCounts.Length; i++) _latestFrames[i] = new RgbColor[_deviceLedCounts[i]];
    }

    public string Url => _url;
    public int Port => _port;
    public bool PortFallback => _portFallback;

    public static bool IsValidPreferredPort(int port) => port == 0 || (port >= 1024 && port <= 65535);
    public string Token => _token;
    public IFirmwareController Firmware => _runtime.Firmware;
    public KeyboardLayout Layout => _runtime.Layout;
    public TopLapRgbRuntime Runtime => _runtime;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TcpListener? listener = null;
        _portFallback = false;
        int preferredPort = _options.PreferredPort;
        if (preferredPort != 0 && !IsValidPreferredPort(preferredPort))
        {
            Report($"warning: invalid preferred port {preferredPort}, using automatic port", LogSeverity.Warn);
            preferredPort = 0;
        }
        int lastUsedPort = _runtime.GetGlobalStateSnapshot().LastUsedPort;
        if (!IsValidPreferredPort(lastUsedPort)) lastUsedPort = 0;

        if (preferredPort > 0 && !TryBindLoopback(preferredPort, out listener))
        {
            Report($"warning: preferred port {preferredPort} unavailable, falling back", LogSeverity.Warn);
            _portFallback = true;
        }
        if (listener == null && lastUsedPort > 0 && lastUsedPort != preferredPort
            && !TryBindLoopback(lastUsedPort, out listener))
        {
            Report($"warning: last used port {lastUsedPort} unavailable, picking a new port", LogSeverity.Warn);
        }
        if (listener == null)
        {
            for (int attempt = 0; attempt < AutoPortProbeAttempts && listener == null; attempt++)
                TryBindLoopback(Random.Shared.Next(AutoPortMin, AutoPortMax + 1), out listener);
        }
        if (listener == null)
        {
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
        }
        _port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _url = $"http://127.0.0.1:{_port}";
        _listener = listener;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _serverCts = cts;
        _acceptTask = Task.Run(() => AcceptLoopAsync(listener, cts.Token), CancellationToken.None);
        _runtime.Start();
        _runtime.RecordLastUsedPort(_port);
        StartDeviceChangeMonitor();
        var views = _runtime.GetDeviceViews();
        Report($"console={_url} layout={_runtime.Layout?.Id ?? ""} hardware={(views.Any(v => v.Attached) ? "user" : "none")}");
        return Task.CompletedTask;
    }

    private static bool TryBindLoopback(int port, out TcpListener? listener)
    {
        listener = null;
        var candidate = new TcpListener(IPAddress.Loopback, port);
        try
        {
            candidate.Start();
            listener = candidate;
            return true;
        }
        catch (SocketException)
        {
            candidate.Stop();
            return false;
        }
    }

    private void StartDeviceChangeMonitor()
    {
        if (_options.HardwareRecoverer == null && _options.DeviceDiscoverer == null) return;
        var monitor = new HidDeviceChangeMonitor
        {
            InterfacePathFilter = _options.InterfacePathFilter,
            Log = Report,
        };
        monitor.DeviceArrived += _runtime.NotifyHardwareChanged;
        monitor.InterfaceArrived += _ =>
        {
            InvalidateUnadaptedDevices();
            OnStateDirty("devices");
        };
        if (_options.DeviceDiscoverer != null) monitor.InterfaceArrived += path => _runtime.NotifyDeviceDiscovery(path);
        if (monitor.Start())
        {
            _deviceChanges = monitor;
            return;
        }
        Report("设备热插拔监听不可用：" + monitor.LastError, LogSeverity.Warn);
        monitor.Dispose();
    }

    private UnadaptedDevicePayload[] GetUnadaptedDevices()
    {
        var provider = _options.UnadaptedDevices;
        if (provider == null) return [];
        lock (_unadaptedGate)
        {
            long now = Environment.TickCount64;
            if (_unadaptedCache != null && now - _unadaptedFetchedAtMs < UnadaptedRefreshIntervalMs) return _unadaptedCache;
            IReadOnlyList<UnadaptedHidDevice> raw;
            try { raw = provider(); }
            catch { raw = []; }
            _unadaptedCache = raw
                .Where(d => d != null)
                .Select(d => new UnadaptedDevicePayload(d.Name, d.VendorId.ToString("X4"), d.ProductId.ToString("X4")))
                .ToArray();
            _unadaptedFetchedAtMs = now;
            return _unadaptedCache;
        }
    }

    private void InvalidateUnadaptedDevices()
    {
        lock (_unadaptedGate)
        {
            _unadaptedCache = null;
            _unadaptedFetchedAtMs = 0;
        }
    }

    public void ApplyState(LightingState state) => _runtime.ApplyState(state);
    public void SuspendOutput() => _runtime.SuspendOutput();
    public bool ResumeOutput() => _runtime.ResumeOutput();
    public void DetachHardware() => _runtime.DetachHardware();
    public void AttachHardware(ILightingDevice? device) => _runtime.AttachHardware(device);

    public async Task StopAsync()
    {
        HidDeviceChangeMonitor? deviceChanges;
        CancellationTokenSource? cts;
        TcpListener? listener;
        Task? acceptTask;
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            deviceChanges = _deviceChanges;
            _deviceChanges = null;
            cts = _serverCts;
            _serverCts = null;
            listener = _listener;
            _listener = null;
            acceptTask = _acceptTask;
            _acceptTask = null;
        }
        UnsubscribeRuntimeEvents();
        deviceChanges?.Dispose();
        EnqueueEventToClients(EncodeEvent(JsonSerializer.Serialize(new ShutdownEventPayload("shutdown"), HostJsonContext.Default.ShutdownEventPayload)));
        await WaitConnectionDrainAsync(ShutdownGraceMs).ConfigureAwait(false);
        if (cts != null)
        {
            try { cts.Cancel(); }
            catch { }
        }
        if (listener != null)
        {
            try { listener.Stop(); }
            catch { }
        }
        if (acceptTask != null)
        {
            try { await acceptTask.ConfigureAwait(false); }
            catch { }
        }
        await _runtime.StopAsync().ConfigureAwait(false);
        WsClient[] clients;
        lock (_gate)
        {
            clients = _clients.ToArray();
            _clients.Clear();
            Interlocked.Exchange(ref _clientCount, 0);
        }
        foreach (var client in clients) client.Close();
        cts?.Dispose();
        await WaitConnectionDrainAsync(ConnectionDrainTimeoutMs).ConfigureAwait(false);
    }

    private void UnsubscribeRuntimeEvents()
    {
        _runtime.FrameRendered -= OnFrameRendered;
        _runtime.StateDirty -= OnStateDirty;
        _runtime.CalibrationChanged -= OnCalibrationChanged;
        _runtime.DevicesChanged -= OnDevicesChanged;
        _runtime.DeviceStateChanged -= OnDeviceStateChanged;
        _runtime.NativeRequestChanged -= OnNativeRequestChanged;
        _runtime.Log -= OnRuntimeLog;
        if (_options.StateChanged != null) _runtime.StateChanged -= _options.StateChanged;
    }

    public async ValueTask DisposeAsync()
    {
        _runtime.StopCalibration();
        await StopAsync().ConfigureAwait(false);
    }

    /// <summary>解析 /api/hotkeys 请求体；根对象未带 globalBindings 时沿用当前全局绑定，显式携带（含空数组）按请求原样应用。</summary>
    internal static HotkeyConfig? ParseHotkeyConfigRequest(byte[] body, HotkeyConfig current)
    {
        var root = JsonNode.Parse(body) as JsonObject;
        if (root == null) return JsonSerializer.Deserialize(body, HostJsonContext.Default.HotkeyConfig);
        if (!root.Any(p => string.Equals(p.Key, "globalBindings", StringComparison.OrdinalIgnoreCase)))
        {
            string bindingsJson = JsonSerializer.Serialize(current.GlobalBindings ?? [], HostJsonContext.Default.ListGlobalHotkeyBinding);
            root["globalBindings"] = JsonNode.Parse(bindingsJson);
        }
        return root.Deserialize(HostJsonContext.Default.HotkeyConfig);
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }
            client.NoDelay = true;
            Task connection = Task.Run(() => HandleConnectionAsync(client, cancellationToken), CancellationToken.None);
            _connections.TryAdd(connection, 0);
            _ = connection.ContinueWith(t => _connections.TryRemove(t, out _), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task WaitConnectionDrainAsync(int timeoutMs)
    {
        Task[] pending = _connections.Keys.ToArray();
        if (pending.Length == 0) return;
        try
        {
            await Task.WhenAny(Task.WhenAll(pending), Task.Delay(timeoutMs)).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken cancellationToken)
    {
        bool keepOpen = false;
        NetworkStream? stream = null;
        try
        {
            stream = client.GetStream();
            var parsed = await ReadHttpRequestAsync(stream, cancellationToken).ConfigureAwait(false);
            if (parsed.ErrorStatus != 0)
            {
                await WriteStatusAsync(stream, parsed.ErrorStatus, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (parsed.Request == null) return;

            var req = parsed.Request;
            if (string.Equals(req.Path, "/ws", StringComparison.Ordinal))
            {
                keepOpen = await HandleWebSocketAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (string.Equals(req.Method, "GET", StringComparison.Ordinal))
            {
                await HandleGetAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (string.Equals(req.Method, "POST", StringComparison.Ordinal))
            {
                await HandlePostAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            }

            await WriteStatusAsync(stream, 405, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Report($"http error: {ex.GetType().Name} {ex.Message}", LogSeverity.Error);
            if (stream != null)
            {
                try { await WriteStatusAsync(stream, 500, CancellationToken.None).ConfigureAwait(false); }
                catch { }
            }
        }
        finally
        {
            if (!keepOpen)
            {
                try { stream?.Dispose(); } catch { }
                try { client.Dispose(); } catch { }
            }
        }
    }

}
