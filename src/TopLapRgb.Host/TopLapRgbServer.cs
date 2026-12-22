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
    public required KeyboardLayout Layout { get; init; }
    public required LightingState State { get; init; }
    public IFirmwareController? Firmware { get; init; }
    public ILightingDevice? Device { get; init; }
    public IAudioSpectrumSource? Audio { get; init; }
    public IScreenSampleSource? Screen { get; init; }
    public ITelemetryProvider? Telemetry { get; init; }
    public SystemPowerStatusMonitor? Power { get; init; }
    public GlobalIdleMonitor? Idle { get; init; }
    public RawInputKeyboard? RawInput { get; init; }
    public IAcpiKeyEventSource? AcpiKeyEvents { get; init; }
    public HotkeyConfig? Hotkeys { get; init; }
    public Action<HotkeyConfig>? HotkeysChanged { get; init; }
    public string? LeaseWarning { get; init; }
    public Func<ILightingDevice?, HardwareRecoveryResult?>? HardwareRecoverer { get; init; }
    public Func<string, bool>? InterfacePathFilter { get; init; }
    public Action<LightingState>? StateChanged { get; init; }
    public Func<LightingState, CancellationToken, Task>? StatePersistAsync { get; init; }
    public Action<string>? Log { get; init; }
    public string? Token { get; init; }
    public int PreferredPort { get; init; }
    public bool ServeEmbeddedUi { get; init; } = true;
}

/// <summary>进程内 127.0.0.1 HTTP + WebSocket 控制台宿主（基于 TcpListener），薄适配 TopLapRgbRuntime。</summary>
public sealed class TopLapRgbServer : IAsyncDisposable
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
    private readonly RgbColor[] _latestFrame;
    private bool _hasLatestFrame;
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
        _latestFrame = new RgbColor[options.Layout.Leds.Length];
        _log = options.Log;
        _serveUi = options.ServeEmbeddedUi;
        _runtime = new TopLapRgbRuntime(new TopLapRgbRuntimeOptions
        {
            Layout = options.Layout,
            State = options.State,
            Firmware = options.Firmware,
            Device = options.Device,
            Audio = options.Audio,
            Screen = options.Screen,
            Telemetry = options.Telemetry,
            Power = options.Power,
            Idle = options.Idle,
            RawInput = options.RawInput,
            AcpiKeyEvents = options.AcpiKeyEvents,
            Hotkeys = options.Hotkeys,
            Log = Report,
            FrameDemand = () => Volatile.Read(ref _clientCount) > 0,
            HardwareRecoverer = options.HardwareRecoverer,
            StatePersistAsync = options.StatePersistAsync,
        });
        _runtime.FrameRendered += OnFrameRendered;
        _runtime.StateDirty += OnStateDirty;
        _runtime.CalibrationChanged += OnCalibrationChanged;
        _runtime.Log += OnRuntimeLog;
        if (options.StateChanged != null) _runtime.StateChanged += options.StateChanged;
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
            Report($"warning: invalid preferred port {preferredPort}, using automatic port");
            preferredPort = 0;
        }
        int lastUsedPort = _runtime.GetStateSnapshot().LastUsedPort;
        if (!IsValidPreferredPort(lastUsedPort)) lastUsedPort = 0;

        if (preferredPort > 0 && !TryBindLoopback(preferredPort, out listener))
        {
            Report($"warning: preferred port {preferredPort} unavailable, falling back");
            _portFallback = true;
        }
        if (listener == null && lastUsedPort > 0 && lastUsedPort != preferredPort
            && !TryBindLoopback(lastUsedPort, out listener))
        {
            Report($"warning: last used port {lastUsedPort} unavailable, picking a new port");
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
        Report($"console={_url} layout={_runtime.Layout.Id} hardware={(_options.Device != null ? "user" : "none")}");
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
        if (_options.HardwareRecoverer == null) return;
        var monitor = new HidDeviceChangeMonitor
        {
            InterfacePathFilter = _options.InterfacePathFilter,
            Log = Report,
        };
        monitor.DeviceArrived += _runtime.NotifyHardwareChanged;
        if (monitor.Start())
        {
            _deviceChanges = monitor;
            return;
        }
        Report("设备热插拔监听不可用：" + monitor.LastError);
        monitor.Dispose();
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
            Report($"http error: {ex.GetType().Name} {ex.Message}");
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

    private async Task HandleGetAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        switch (req.Path)
        {
            case "/":
            {
                if (!_serveUi)
                {
                    await WriteStatusAsync(stream, 404, cancellationToken).ConfigureAwait(false);
                    return;
                }
                var index = LoadText("index.html")?.Replace("__TOKEN__", _token);
                if (index == null)
                {
                    await WriteStatusAsync(stream, 404, cancellationToken).ConfigureAwait(false);
                    return;
                }
                await WriteTextAsync(stream, 200, index, HtmlContentType, "no-store", cancellationToken).ConfigureAwait(false);
                return;
            }
            case "/api/version":
            {
                var version = typeof(TopLapRgbServer).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(new VersionPayload(version), HostJsonContext.Default.VersionPayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
                return;
            }
            case "/api/state":
            {
                var layout = _runtime.Layout;
                var state = _runtime.GetStateSnapshot();
                var firmware = _runtime.Firmware.State;
                var payload = new StateResponsePayload(
                    Layout: new LayoutPayload(
                        layout.Id,
                        layout.Name,
                        layout.Width,
                        layout.Height,
                        layout.Zones.Select(z => new ZonePayload(z.Id, z.Name)).ToArray(),
                        layout.Leds.Select(l => new LedPayload(l.Index, l.Id, l.Label, l.X, l.Y, l.Width, l.Height, l.Zone)).ToArray()),
                    Effects: _runtime.Effects.Select(e => new EffectPayload(e.Id, e.Name, e.MinCap, e.Schema)).ToArray(),
                    Firmware: firmware,
                    HardwareAttached: _runtime.HardwareAttached,
                    HardwareFaulted: _runtime.HardwareFaulted,
                    LeaseWarning: _options.LeaseWarning ?? "",
                    Device: new DevicePayload(
                        _runtime.HardwareAttached,
                        _runtime.DeviceDriverId ?? "",
                        _runtime.DeviceKey ?? "",
                        layout.Id,
                        layout.Name),
                    Capabilities: new CapabilitiesPayload(
                        _options.Audio != null,
                        _options.Screen != null,
                        _options.Telemetry != null,
                        firmware.CanRead,
                        firmware.CanWritePersist,
                        _runtime.SupportsCalibration),
                    Server: new ServerPayload(_options.PreferredPort, _port, _portFallback),
                    State: state);
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(payload, HostJsonContext.Default.StateResponsePayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
                return;
            }
            case "/api/hotkeys":
            {
                var config = _runtime.GetHotkeys();
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(config, HostJsonContext.Default.HotkeyConfig), JsonContentType, null, cancellationToken).ConfigureAwait(false);
                return;
            }
            default:
            {
                if (!_serveUi)
                {
                    await WriteStatusAsync(stream, 404, cancellationToken).ConfigureAwait(false);
                    return;
                }
                string rel = req.Path.Replace('\\', '/').TrimStart('/');
                if (rel.Length == 0 || rel.Contains("..", StringComparison.Ordinal) || rel.IndexOf('\0') >= 0)
                {
                    await WriteStatusAsync(stream, 404, cancellationToken).ConfigureAwait(false);
                    return;
                }
                string key = rel.Replace('/', '.');
                if (!ResourceMap.Value.TryGetValue(key, out string? resource))
                {
                    await WriteStatusAsync(stream, 404, cancellationToken).ConfigureAwait(false);
                    return;
                }
                using var resStream = typeof(TopLapRgbServer).Assembly.GetManifestResourceStream(resource);
                if (resStream == null)
                {
                    await WriteStatusAsync(stream, 404, cancellationToken).ConfigureAwait(false);
                    return;
                }
                await WriteStreamAsync(stream, 200, resStream, ContentType(rel), cancellationToken).ConfigureAwait(false);
                return;
            }
        }
    }

    private async Task HandlePostAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        switch (req.Path)
        {
            case "/api/state":
                await HandlePostStateAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            case "/api/trigger":
                await HandlePostTriggerAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            case "/api/firmware/preset":
                await HandlePostFirmwarePresetAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            case "/api/firmware/save":
                await HandlePostFirmwareSaveAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            case "/api/hotkeys":
                await HandlePostHotkeysAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            case "/api/calibration/start":
                await HandlePostCalibrationStartAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            case "/api/calibration/step":
                await HandlePostCalibrationStepAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            case "/api/calibration/export":
                await HandlePostCalibrationExportAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            case "/api/calibration/stop":
                await HandlePostCalibrationStopAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            default:
                await WriteStatusAsync(stream, 404, cancellationToken).ConfigureAwait(false);
                return;
        }
    }

    private async Task HandlePostStateAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, status) = await TryReadBodyAsync(stream, req, MaxStateBodyBytes, cancellationToken).ConfigureAwait(false);
        if (status != 0) { await WriteStatusAsync(stream, status, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false); return; }
        try
        {
            var next = JsonSerializer.Deserialize(body, HostJsonContext.Default.LightingState);
            if (next == null) { await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false); return; }
            next.Layers ??= new List<LayerState>();
            next.Layers = next.Layers.Where(l => l != null).ToList();
            _runtime.ApplyState(next);
            await WriteStatusAsync(stream, 200, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandlePostTriggerAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, status) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (status != 0) { await WriteStatusAsync(stream, status, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false); return; }
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                await WriteStatusAsync(stream, 200, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (doc.RootElement.TryGetProperty("releaseAll", out var ra) && ra.ValueKind == JsonValueKind.True)
            {
                _runtime.ReleaseAll();
                await WriteStatusAsync(stream, 200, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (doc.RootElement.TryGetProperty("led", out var el) && el.TryGetInt32(out int led))
            {
                bool pressed = !(doc.RootElement.TryGetProperty("pressed", out var p) && p.ValueKind == JsonValueKind.False);
                _runtime.Trigger(led, pressed);
            }
            await WriteStatusAsync(stream, 200, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandlePostFirmwarePresetAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, readStatus) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (readStatus != 0) { await WriteStatusAsync(stream, readStatus, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false); return; }
        string? presetId = null;
        bool persist = false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体必须是 JSON 对象", cancellationToken).ConfigureAwait(false);
                return;
            }
            if (!doc.RootElement.TryGetProperty("presetId", out var presetEl) || presetEl.ValueKind != JsonValueKind.String)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "缺少 presetId", cancellationToken).ConfigureAwait(false);
                return;
            }
            presetId = presetEl.GetString();
            if (string.IsNullOrWhiteSpace(presetId))
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "presetId 不能为空", cancellationToken).ConfigureAwait(false);
                return;
            }
            if (doc.RootElement.TryGetProperty("persist", out var persistEl))
            {
                if (persistEl.ValueKind != JsonValueKind.True && persistEl.ValueKind != JsonValueKind.False)
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "persist 必须是布尔值", cancellationToken).ConfigureAwait(false);
                    return;
                }
                persist = persistEl.ValueKind == JsonValueKind.True;
            }
        }
        catch (JsonException)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体不是有效 JSON", cancellationToken).ConfigureAwait(false);
            return;
        }

        var status = _runtime.SwitchFirmwarePreset(presetId!, persist);
        switch (status)
        {
            case FirmwareOperationStatus.Ok:
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(new FirmwarePresetPayload(presetId!, persist), HostJsonContext.Default.FirmwarePresetPayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.Unavailable:
                await WriteControlErrorAsync(stream, 409, "firmware_unavailable", "未检测到兼容硬件，固件预设不可用", cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.PresetNotFound:
                await WriteControlErrorAsync(stream, 404, "preset_not_found", $"未知固件预设：{presetId}", cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.PersistUnavailable:
                await WriteControlErrorAsync(stream, 409, "persist_unavailable", "当前硬件不支持写入闪存存档", cancellationToken).ConfigureAwait(false);
                break;
            default:
                await WriteControlErrorAsync(stream, 409, "switch_failed", "固件预设切换失败", cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task HandlePostFirmwareSaveAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, readStatus) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (readStatus != 0) { await WriteStatusAsync(stream, readStatus, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false); return; }
        bool persist = false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体必须是 JSON 对象", cancellationToken).ConfigureAwait(false);
                return;
            }
            if (doc.RootElement.TryGetProperty("persist", out var persistEl))
            {
                if (persistEl.ValueKind != JsonValueKind.True && persistEl.ValueKind != JsonValueKind.False)
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "persist 必须是布尔值", cancellationToken).ConfigureAwait(false);
                    return;
                }
                persist = persistEl.ValueKind == JsonValueKind.True;
            }
        }
        catch (JsonException)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体不是有效 JSON", cancellationToken).ConfigureAwait(false);
            return;
        }

        var status = _runtime.SaveFirmwareFrame(persist);
        switch (status)
        {
            case FirmwareOperationStatus.Ok:
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(new FirmwareSavePayload(persist), HostJsonContext.Default.FirmwareSavePayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.Unavailable:
                await WriteControlErrorAsync(stream, 409, "firmware_unavailable", "未检测到兼容硬件，无法写入固件", cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.PersistUnavailable:
                await WriteControlErrorAsync(stream, 409, "persist_unavailable", "当前硬件不支持写入闪存存档", cancellationToken).ConfigureAwait(false);
                break;
            default:
                await WriteControlErrorAsync(stream, 409, "save_failed", "当前画面写入固件失败", cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task HandlePostHotkeysAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, readStatus) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (readStatus != 0) { await WriteStatusAsync(stream, readStatus, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false); return; }
        HotkeyConfig? config;
        try
        {
            config = ParseHotkeyConfigRequest(body, _runtime.GetHotkeys());
        }
        catch (JsonException)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "热键配置 JSON 无效", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (config == null)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "热键配置不能为空", cancellationToken).ConfigureAwait(false);
            return;
        }
        HotkeyConfig applied;
        try
        {
            applied = await _runtime.ApplyHotkeysAsync(config).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await WriteControlErrorAsync(stream, 500, "hotkey_apply_failed", $"热键配置应用失败：{ex.GetType().Name} {ex.Message}", cancellationToken).ConfigureAwait(false);
            return;
        }
        _options.HotkeysChanged?.Invoke(applied);
        await WriteTextAsync(stream, 200, JsonSerializer.Serialize(applied, HostJsonContext.Default.HotkeyConfig), JsonContentType, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> HandleWebSocketAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!AuthorizedOrigin(req) || !TokenMatches(GetQueryValue(req.Query, "token")))
        {
            await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false);
            return false;
        }

        string upgrade = req.GetHeader("Upgrade");
        string connection = req.GetHeader("Connection");
        string wsKey = req.GetHeader("Sec-WebSocket-Key").Trim();
        if (!string.Equals(req.Method, "GET", StringComparison.Ordinal)
            || !string.Equals(upgrade, "websocket", StringComparison.OrdinalIgnoreCase)
            || !connection.Contains("upgrade", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(wsKey))
        {
            await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false);
            return false;
        }

        byte[] acceptHash = SHA1.HashData(Encoding.ASCII.GetBytes(wsKey + WebSocketGuid));
        string acceptKey = Convert.ToBase64String(acceptHash);
        byte[] handshake = Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n");
        await stream.WriteAsync(handshake, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        using var socket = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(30));
        var client = new WsClient(socket, _runtime.Layout.Leds.Length);
        bool stopping;
        lock (_gate)
        {
            stopping = _stopping;
            if (!stopping)
            {
                if (_hasLatestFrame) client.CopyFrame(_latestFrame);
                _clients.Add(client);
                Interlocked.Increment(ref _clientCount);
            }
        }
        if (stopping)
        {
            await CloseSocketAsync(socket, WebSocketCloseStatus.EndpointUnavailable).ConfigureAwait(false);
            return false;
        }

        client.Kick();
        _runtime.NotifyUserActivity();
        var pump = client.RunAsync(RemoveClient, cancellationToken);
        var buffer = new byte[512];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException)
        {
        }
        finally
        {
            RemoveClient(client);
            client.Close();
            try { await pump.ConfigureAwait(false); }
            catch { }
        }
        return false;
    }

    private void OnFrameRendered(ReadOnlyMemory<RgbColor> frame)
    {
        WsClient[] targets;
        lock (_gate)
        {
            ReadOnlySpan<RgbColor> pixels = frame.Span;
            pixels.CopyTo(_latestFrame);
            _hasLatestFrame = true;
            if (_clients.Count == 0) return;
            foreach (var client in _clients) client.CopyFrame(pixels);
            targets = _clients.ToArray();
        }
        foreach (var client in targets) client.Kick();
    }

    private void OnStateDirty(string reason) =>
        BroadcastEvent(JsonSerializer.Serialize(new StateDirtyEventPayload("state-dirty", reason), HostJsonContext.Default.StateDirtyEventPayload));

    private void OnCalibrationChanged(CalibrationEventSnapshot snapshot) =>
        BroadcastEvent(JsonSerializer.Serialize(ToCalibrationEventPayload(snapshot), HostJsonContext.Default.CalibrationEventPayload));

    private async Task HandlePostCalibrationStartAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, errorStatus) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (errorStatus != 0) { await WriteStatusAsync(stream, errorStatus, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteControlErrorAsync(stream, 400, "invalid_json", "缺少请求体", cancellationToken).ConfigureAwait(false); return; }
        CalibrationStartRequest? request;
        try { request = JsonSerializer.Deserialize(body, HostJsonContext.Default.CalibrationStartRequest); }
        catch (JsonException) { await WriteControlErrorAsync(stream, 400, "invalid_json", "请求体 JSON 无效", cancellationToken).ConfigureAwait(false); return; }
        var mode = (request?.Mode?.Trim().ToLowerInvariant()) switch
        {
            "unknown" => KeyCalibrationMode.Unknown,
            "all" => KeyCalibrationMode.All,
            "check" or null or "" => KeyCalibrationMode.Check,
            _ => (KeyCalibrationMode?)null,
        };
        if (mode == null)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_mode", "mode 仅支持 check / unknown / all", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!_runtime.StartCalibration(mode.Value, out var snapshot, out string? error) || snapshot == null)
        {
            await WriteControlErrorAsync(stream, 409, "calibration_unavailable", error ?? "无法启动校准", cancellationToken).ConfigureAwait(false);
            return;
        }
        var ev = ToCalibrationEventPayload(snapshot);
        await WriteTextAsync(stream, 200, JsonSerializer.Serialize(ev, HostJsonContext.Default.CalibrationEventPayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandlePostCalibrationStepAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, errorStatus) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (errorStatus != 0) { await WriteStatusAsync(stream, errorStatus, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteControlErrorAsync(stream, 400, "invalid_json", "缺少请求体", cancellationToken).ConfigureAwait(false); return; }
        CalibrationStepRequest? request;
        try { request = JsonSerializer.Deserialize(body, HostJsonContext.Default.CalibrationStepRequest); }
        catch (JsonException) { await WriteControlErrorAsync(stream, 400, "invalid_json", "请求体 JSON 无效", cancellationToken).ConfigureAwait(false); return; }
        if (request == null || string.IsNullOrWhiteSpace(request.Action))
        {
            await WriteControlErrorAsync(stream, 400, "invalid_action", "缺少 action 字段", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!_runtime.StepCalibration(request.Action, request.Mode, request.Label, request.Index, out var snapshot, out string? error))
        {
            await WriteControlErrorAsync(stream, 400, "calibration_step_failed", error ?? "校准操作失败", cancellationToken).ConfigureAwait(false);
            return;
        }
        var ev = ToCalibrationEventPayload(snapshot);
        await WriteTextAsync(stream, 200, JsonSerializer.Serialize(ev, HostJsonContext.Default.CalibrationEventPayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandlePostCalibrationExportAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, errorStatus) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (errorStatus != 0) { await WriteStatusAsync(stream, errorStatus, cancellationToken).ConfigureAwait(false); return; }
        CalibrationExportRequest? request = null;
        if (body != null && body.Length > 0)
        {
            try { request = JsonSerializer.Deserialize(body, HostJsonContext.Default.CalibrationExportRequest); }
            catch (JsonException) { await WriteControlErrorAsync(stream, 400, "invalid_json", "请求体 JSON 无效", cancellationToken).ConfigureAwait(false); return; }
        }
        var (fileName, markdown, diff) = _runtime.ExportCalibration(request?.Note);
        var resp = new CalibrationExportResponse(fileName, markdown, diff);
        await WriteTextAsync(stream, 200, JsonSerializer.Serialize(resp, HostJsonContext.Default.CalibrationExportResponse), JsonContentType, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandlePostCalibrationStopAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var snapshot = _runtime.StopCalibration();
        var ev = ToCalibrationEventPayload(snapshot);
        await WriteTextAsync(stream, 200, JsonSerializer.Serialize(ev, HostJsonContext.Default.CalibrationEventPayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
    }

    private static CalibrationEventPayload ToCalibrationEventPayload(CalibrationEventSnapshot snapshot) =>
        new(
            Type: "cal_event",
            Phase: snapshot.Phase.ToString(),
            Mode: snapshot.Mode.ToString().ToLowerInvariant(),
            Index: snapshot.Index,
            Total: snapshot.Total,
            CurrentOffset: snapshot.CurrentOffset,
            CapturePaused: snapshot.CapturePaused,
            CapturedCount: snapshot.CapturedCount,
            Recent: snapshot.Recent,
            UnlitKeys: snapshot.UnlitKeys,
            VerifyInput: snapshot.VerifyInput,
            VerifyOffset: snapshot.VerifyOffset,
            VerifyExpectedKeyId: snapshot.VerifyExpectedKeyId,
            VerifyError: snapshot.VerifyError,
            VerifyResults: snapshot.VerifyResults);

    private void OnRuntimeLog(string line)
    {
        string message = line.StartsWith("[toplaprgb] ", StringComparison.Ordinal) ? line[12..] : line;
        if (message.Length == 0) return;
        if (!message.Contains("硬件", StringComparison.Ordinal) && !message.Contains("固件", StringComparison.Ordinal)
            && !message.Contains("ACPI 热键", StringComparison.Ordinal) && !message.Contains("音频", StringComparison.Ordinal)) return;
        string? level;
        if (message.Contains("已恢复", StringComparison.Ordinal)) level = "info";
        else if (message.Contains("失败", StringComparison.Ordinal) || message.Contains("异常", StringComparison.Ordinal)
            || message.Contains("故障", StringComparison.Ordinal) || message.Contains("已失效", StringComparison.Ordinal))
            level = message.Contains("写入失败", StringComparison.Ordinal) || message.Contains("写入异常", StringComparison.Ordinal)
                || message.Contains("自动恢复失败", StringComparison.Ordinal) ? "error" : "warn";
        else level = null;
        if (level == null) return;
        BroadcastEvent(JsonSerializer.Serialize(new HwEventPayload("hw-event", level, message), HostJsonContext.Default.HwEventPayload));
    }

    private void BroadcastEvent(string json) => EnqueueEventToClients(EncodeEvent(json));

    private static byte[] EncodeEvent(string json)
    {
        byte[] text = Encoding.UTF8.GetBytes(json);
        var payload = new byte[text.Length + 1];
        payload[0] = 0x02;
        Buffer.BlockCopy(text, 0, payload, 1, text.Length);
        return payload;
    }

    private void EnqueueEventToClients(byte[] payload)
    {
        WsClient[] targets;
        lock (_gate)
        {
            if (_clients.Count == 0) return;
            foreach (var client in _clients) client.EnqueueEvent(payload);
            targets = _clients.ToArray();
        }
        foreach (var client in targets) client.Kick();
    }

    private static async Task<(HttpRequestData? Request, int ErrorStatus)> ReadHttpRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headerCts.CancelAfter(HeaderReadTimeoutMs);

        var buf = new byte[MaxHeaderBytes + 4];
        int total = 0;
        int headerEnd = -1;
        while (total < MaxHeaderBytes)
        {
            int read = await stream.ReadAsync(buf.AsMemory(total, Math.Min(2048, MaxHeaderBytes - total)), headerCts.Token).ConfigureAwait(false);
            if (read == 0) return (null, 0);
            int searchFrom = Math.Max(0, total - 3);
            total += read;
            int idx = buf.AsSpan(searchFrom, total - searchFrom).IndexOf(HeaderTerminator);
            if (idx >= 0)
            {
                headerEnd = searchFrom + idx;
                break;
            }
        }
        if (headerEnd < 0) return (null, total >= MaxHeaderBytes ? 431 : 400);

        int bodyStart = headerEnd + HeaderTerminator.Length;
        byte[] leftover = bodyStart < total ? buf.AsSpan(bodyStart, total - bodyStart).ToArray() : [];
        string headerText = Encoding.ASCII.GetString(buf, 0, headerEnd);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return (null, 400);

        string[] requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 3) return (null, 400);
        string method = requestLine[0];
        string target = requestLine[1];
        if (!target.StartsWith('/')) return (null, 400);

        int qIdx = target.IndexOf('?');
        string rawPath = qIdx >= 0 ? target[..qIdx] : target;
        string query = qIdx >= 0 ? target[(qIdx + 1)..] : "";
        string path;
        try
        {
            path = Uri.UnescapeDataString(rawPath);
        }
        catch
        {
            return (null, 400);
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) return (null, 400);
            string name = lines[i][..colon].Trim();
            string value = lines[i][(colon + 1)..].Trim();
            headers[name] = headers.TryGetValue(name, out string? existing) ? $"{existing}, {value}" : value;
        }

        return (new HttpRequestData(method, path, query, headers, leftover), 0);
    }

    private static async Task<(byte[]? Body, int ErrorStatus)> TryReadBodyAsync(
        NetworkStream stream,
        HttpRequestData req,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var bodyCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bodyCts.CancelAfter(BodyReadTimeoutMs);

        string transferEncoding = req.GetHeader("Transfer-Encoding");
        if (transferEncoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            return await ReadChunkedBodyAsync(stream, req.InitialBody, maxBytes, bodyCts.Token).ConfigureAwait(false);
        }

        string clHeader = req.GetHeader("Content-Length");
        if (string.IsNullOrEmpty(clHeader))
        {
            return req.InitialBody.Length == 0 ? (null, 0) : (null, 400);
        }
        if (!long.TryParse(clHeader, out long contentLength) || contentLength < 0)
            return (null, 400);
        if (contentLength > maxBytes)
        {
            // 先把客户端已在发送的正文收掉（有上限），避免服务端提前关闭连接时
            // HttpClient 在写入阶段收到 RST，导致本应拿到 413 的请求变成传输异常。
            await DrainOversizedBodyAsync(stream, req.InitialBody.Length, contentLength, bodyCts.Token).ConfigureAwait(false);
            return (null, 413);
        }
        if (contentLength == 0)
            return (null, 0);

        var body = new byte[(int)contentLength];
        int copied = Math.Min(req.InitialBody.Length, body.Length);
        Buffer.BlockCopy(req.InitialBody, 0, body, 0, copied);
        int offset = copied;
        while (offset < body.Length)
        {
            int read = await stream.ReadAsync(body.AsMemory(offset, body.Length - offset), bodyCts.Token).ConfigureAwait(false);
            if (read == 0) return (null, 400);
            offset += read;
        }
        return (body, 0);
    }

    private static async Task DrainOversizedBodyAsync(NetworkStream stream, int initialLength, long contentLength, CancellationToken cancellationToken)
    {
        long remaining = contentLength - initialLength;
        if (remaining <= 0) return;
        long limit = Math.Min(remaining, 1024 * 1024);
        var buffer = new byte[8192];
        while (limit > 0)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, limit)), cancellationToken).ConfigureAwait(false);
            if (read == 0) return;
            limit -= read;
        }
    }

    private static async Task<(byte[]? Body, int ErrorStatus)> ReadChunkedBodyAsync(
        NetworkStream stream,
        byte[] initial,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        var pending = new List<byte>(initial);
        var chunkBuf = new byte[4096];
        using var output = new MemoryStream();

        async Task<bool> FillAsync()
        {
            int read = await stream.ReadAsync(chunkBuf.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0) return false;
            pending.AddRange(chunkBuf.AsSpan(0, read));
            return true;
        }

        async Task<string?> ReadLineAsync()
        {
            while (true)
            {
                for (int i = 0; i < pending.Count - 1; i++)
                {
                    if (pending[i] == '\r' && pending[i + 1] == '\n')
                    {
                        string line = Encoding.ASCII.GetString(pending.GetRange(0, i).ToArray());
                        pending.RemoveRange(0, i + 2);
                        return line;
                    }
                }
                if (pending.Count > 256) return null;
                if (!await FillAsync().ConfigureAwait(false)) return null;
            }
        }

        while (true)
        {
            string? sizeLine = await ReadLineAsync().ConfigureAwait(false);
            if (sizeLine == null) return (null, 400);
            int semi = sizeLine.IndexOf(';');
            if (semi >= 0) sizeLine = sizeLine[..semi];
            if (!int.TryParse(sizeLine.Trim(), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int chunkSize) || chunkSize < 0)
                return (null, 400);
            if (chunkSize == 0) break;
            if (output.Length + chunkSize > maxBytes) return (null, 413);

            int need = chunkSize + 2;
            while (pending.Count < need)
            {
                if (!await FillAsync().ConfigureAwait(false)) return (null, 400);
            }
            output.Write(pending.GetRange(0, chunkSize).ToArray(), 0, chunkSize);
            if (pending[chunkSize] != '\r' || pending[chunkSize + 1] != '\n') return (null, 400);
            pending.RemoveRange(0, need);
        }

        return output.Length == 0 ? (null, 0) : (output.ToArray(), 0);
    }

    private static Task WriteControlErrorAsync(NetworkStream stream, int statusCode, string error, string message, CancellationToken cancellationToken) =>
        WriteTextAsync(stream, statusCode, JsonSerializer.Serialize(new ControlErrorPayload(error, message), HostJsonContext.Default.ControlErrorPayload), JsonContentType, null, cancellationToken);

    private static async Task WriteStatusAsync(NetworkStream stream, int statusCode, CancellationToken cancellationToken)
    {
        byte[] header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {statusCode} {ReasonPhrase(statusCode)}\r\n" +
            "Content-Length: 0\r\n" +
            "Connection: close\r\n\r\n");
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteTextAsync(
        NetworkStream stream,
        int statusCode,
        string body,
        string contentType,
        string? cacheControl,
        CancellationToken cancellationToken)
    {
        byte[] payload = Utf8NoBom.GetBytes(body);
        var sb = new StringBuilder(160);
        sb.Append($"HTTP/1.1 {statusCode} {ReasonPhrase(statusCode)}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {payload.Length}\r\n");
        if (!string.IsNullOrEmpty(cacheControl))
            sb.Append($"Cache-Control: {cacheControl}\r\n");
        sb.Append("Connection: close\r\n\r\n");
        byte[] header = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteStreamAsync(
        NetworkStream stream,
        int statusCode,
        Stream content,
        string contentType,
        CancellationToken cancellationToken)
    {
        long length = content.Length;
        byte[] header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {statusCode} {ReasonPhrase(statusCode)}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {length}\r\n" +
            "Connection: close\r\n\r\n");
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await content.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string ReasonPhrase(int statusCode) => statusCode switch
    {
        200 => "OK",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        413 => "Payload Too Large",
        431 => "Request Header Fields Too Large",
        500 => "Internal Server Error",
        _ => "Error",
    };

    private static string GetQueryValue(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return "";
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string rawKey = eq >= 0 ? pair[..eq] : pair;
            if (!TryUnescape(rawKey, out string k) || !string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) continue;
            return eq >= 0 && TryUnescape(pair[(eq + 1)..].Replace('+', ' '), out string value) ? value : "";
        }
        return "";
    }

    private static bool TryUnescape(string text, out string value)
    {
        try
        {
            value = Uri.UnescapeDataString(text);
            return true;
        }
        catch (UriFormatException)
        {
            value = "";
            return false;
        }
    }

    private void RemoveClient(WsClient client)
    {
        lock (_gate)
        {
            if (_clients.Remove(client)) Interlocked.Decrement(ref _clientCount);
        }
    }

    private bool Authorized(HttpRequestData req)
    {
        if (!TokenMatches(req.GetHeader("X-Token"))) return false;
        return AuthorizedOrigin(req);
    }

    private bool TokenMatches(string supplied) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), _tokenBytes);

    private bool AuthorizedOrigin(HttpRequestData req)
    {
        string origin = req.GetHeader("Origin");
        if (string.IsNullOrEmpty(origin)) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && (uri.Host == "127.0.0.1" || uri.Host == "localhost")
            && uri.Port == _port;
    }

    private void Report(string message) => _log?.Invoke(message.StartsWith("[toplaprgb]", StringComparison.Ordinal) ? message : "[toplaprgb] " + message);

    private static Dictionary<string, string> BuildResourceMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in typeof(TopLapRgbServer).Assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;
            string key = name[ResourcePrefix.Length..].Replace('\\', '.').Replace('/', '.');
            map[key] = name;
        }
        return map;
    }

    private static string? LoadText(string name)
    {
        var asm = typeof(TopLapRgbServer).Assembly;
        string? resource = ResourceMap.Value.TryGetValue(name, out string? mapped) ? mapped : null;
        if (resource == null) return null;
        using var stream = asm.GetManifestResourceStream(resource);
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => HtmlContentType,
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".ico" => "image/x-icon",
        ".woff2" => "font/woff2",
        ".woff" => "font/woff",
        ".webmanifest" => "application/manifest+json",
        ".json" => JsonContentType,
        _ => "application/octet-stream",
    };

    private sealed class HttpRequestData(
        string method,
        string path,
        string query,
        Dictionary<string, string> headers,
        byte[] initialBody)
    {
        public string Method { get; } = method;
        public string Path { get; } = path;
        public string Query { get; } = query;
        public byte[] InitialBody { get; } = initialBody;
        public string GetHeader(string name) => headers.TryGetValue(name, out string? value) ? value : "";
    }

    private sealed class WsClient
    {
        private readonly WebSocket _socket;
        private byte[] _front;
        private byte[] _back;
        private readonly Queue<byte[]> _events = new();
        private readonly object _bufLock = new();
        private readonly SemaphoreSlim _signal = new(0, 1);
        private bool _frameDirty;
        private int _closed;

        public WsClient(WebSocket socket, int ledCount)
        {
            _socket = socket;
            _front = new byte[1 + ledCount * 3];
            _back = new byte[1 + ledCount * 3];
            _front[0] = 0x01;
            _back[0] = 0x01;
        }

        public void CopyFrame(ReadOnlySpan<RgbColor> pixels)
        {
            lock (_bufLock)
            {
                int o = 1;
                foreach (var c in pixels)
                {
                    _back[o++] = c.R;
                    _back[o++] = c.G;
                    _back[o++] = c.B;
                }
                _frameDirty = true;
            }
        }

        public void EnqueueEvent(byte[] payload)
        {
            lock (_bufLock)
            {
                if (_events.Count < 64) _events.Enqueue(payload);
            }
        }

        public void Kick()
        {
            if (Volatile.Read(ref _closed) != 0) return;
            try { _signal.Release(); }
            catch (SemaphoreFullException) { }
            catch (ObjectDisposedException) { }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            try { _signal.Release(); }
            catch (SemaphoreFullException) { }
            catch (ObjectDisposedException) { }
        }

        public async Task RunAsync(Action<WsClient> onClosed, CancellationToken token)
        {
            try
            {
                while (Volatile.Read(ref _closed) == 0)
                {
                    await _signal.WaitAsync(token).ConfigureAwait(false);
                    byte[][] events;
                    byte[]? frame = null;
                    lock (_bufLock)
                    {
                        if (_events.Count > 0)
                        {
                            events = _events.ToArray();
                            _events.Clear();
                        }
                        else events = [];
                        if (_frameDirty)
                        {
                            (_front, _back) = (_back, _front);
                            frame = _front;
                            _frameDirty = false;
                        }
                    }
                    foreach (var payload in events)
                        await SendAsync(payload, token).ConfigureAwait(false);
                    if (frame != null)
                        await SendAsync(frame, token).ConfigureAwait(false);
                    if (_socket.State != WebSocketState.Open) break;
                }
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException)
            {
            }
            finally
            {
                onClosed(this);
                await CloseSocketAsync(_socket, WebSocketCloseStatus.NormalClosure).ConfigureAwait(false);
            }
        }

        private async Task SendAsync(byte[] payload, CancellationToken token)
        {
            using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            sendCts.CancelAfter(SendTimeoutMs);
            await _socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Binary, true, sendCts.Token).ConfigureAwait(false);
        }
    }

    private static async Task CloseSocketAsync(WebSocket socket, WebSocketCloseStatus status)
    {
        if (socket.State != WebSocketState.Open) return;
        try
        {
            using var cts = new CancellationTokenSource(CloseTimeoutMs);
            await socket.CloseAsync(status, null, cts.Token).ConfigureAwait(false);
        }
        catch
        {
        }
    }
}
