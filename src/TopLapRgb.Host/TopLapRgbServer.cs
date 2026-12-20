using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Platform.Windows;

namespace TopLapRgb.Host;

public sealed class TopLapRgbServerOptions
{
    public required KeyboardLayout Layout { get; init; }
    public required LightingState State { get; init; }
    public IFirmwareController? Firmware { get; init; }
    public TongfangKeyboard? Keyboard { get; init; }
    public TongfangOutputPipeline? Pipeline { get; init; }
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
    public Func<TongfangKeyboard?, HardwareRecoveryResult?>? HardwareRecoverer { get; init; }
    public Action<LightingState>? StateChanged { get; init; }
    public Func<LightingState, CancellationToken, Task>? StatePersistAsync { get; init; }
    public Action<string>? Log { get; init; }
    public string? Token { get; init; }
    public bool ServeEmbeddedUi { get; init; } = true;
}

/// <summary>进程内 127.0.0.1 HTTP + WebSocket 控制台宿主，薄适配 TopLapRgbRuntime。</summary>
public sealed class TopLapRgbServer : IAsyncDisposable
{
    private const string ResourcePrefix = "TopLapRgb.Playground.wwwroot.";
    private const int MaxStateBodyBytes = 256 * 1024;
    private const int MaxControlBodyBytes = 16 * 1024;

    private static readonly Lazy<Dictionary<string, string>> ResourceMap = new(BuildResourceMap);

    private readonly TopLapRgbRuntime _runtime;
    private readonly TopLapRgbServerOptions _options;
    private readonly string _token;
    private readonly byte[] _tokenBytes;
    private readonly Action<string>? _log;
    private readonly bool _serveUi;
    private readonly List<WsClient> _clients = new();
    private readonly object _gate = new();
    private readonly RgbColor[] _latestFrame;
    private bool _hasLatestFrame;
    private WebApplication? _app;
    private HidDeviceChangeMonitor? _deviceChanges;
    private string _url = "";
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
            Keyboard = options.Keyboard,
            Pipeline = options.Pipeline,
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
        _runtime.Log += OnRuntimeLog;
        if (options.StateChanged != null) _runtime.StateChanged += options.StateChanged;
    }

    public string Url => _url;
    public string Token => _token;
    public IFirmwareController Firmware => _runtime.Firmware;
    public KeyboardLayout Layout => _runtime.Layout;
    public TopLapRgbRuntime Runtime => _runtime;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.UseWebSockets();
        MapRoutes(app);
        _app = app;
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        _url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        _runtime.Start();
        StartDeviceChangeMonitor();
        Report($"console={_url} layout={_runtime.Layout.Id} hardware={(_options.Keyboard != null ? "user" : "none")}");
    }

    /// <summary>HID 接口路径形如 \\?\hid#vid_048d&pid_600b&amp;mi_01#...；无法识别 VID 的路径放行，避免漏掉恢复机会。</summary>
    internal static bool IsTongfangHidPath(string path)
    {
        const string marker = "vid_";
        int index = 0;
        while ((index = path.IndexOf(marker, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int valueStart = index + marker.Length;
            bool boundaryBefore = index == 0 || path[index - 1] is '#' or '&' or '\\' or '/';
            bool boundaryAfter = valueStart + 4 == path.Length || (valueStart + 4 < path.Length && path[valueStart + 4] is '&' or '#' or '\\');
            if (boundaryBefore && boundaryAfter
                && ushort.TryParse(path.AsSpan(valueStart, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort vendorId))
                return vendorId == TongfangIds.VendorId;
            index = valueStart;
        }
        return true;
    }

    private void StartDeviceChangeMonitor()
    {
        if (_options.HardwareRecoverer == null) return;
        var monitor = new HidDeviceChangeMonitor
        {
            InterfacePathFilter = IsTongfangHidPath,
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
    public void AttachHardware(TongfangKeyboard? keyboard, TongfangOutputPipeline? pipeline) => _runtime.AttachHardware(keyboard, pipeline);

    public async Task StopAsync()
    {
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
        }
        var deviceChanges = _deviceChanges;
        _deviceChanges = null;
        deviceChanges?.Dispose();
        await _runtime.StopAsync().ConfigureAwait(false);
        WsClient[] clients;
        lock (_gate)
        {
            clients = _clients.ToArray();
            _clients.Clear();
            Interlocked.Exchange(ref _clientCount, 0);
        }
        foreach (var client in clients) client.Close();
        var app = _app;
        _app = null;
        if (app != null)
        {
            try { await app.StopAsync().ConfigureAwait(false); }
            catch { }
            try { await app.DisposeAsync().ConfigureAwait(false); }
            catch { }
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>解析 /api/hotkeys 请求体；根对象未带 globalBindings 时沿用当前全局绑定，显式携带（含空数组）按请求原样应用。</summary>
    internal static HotkeyConfig? ParseHotkeyConfigRequest(byte[] body, HotkeyConfig current)
    {
        var root = JsonNode.Parse(body) as JsonObject;
        if (root == null) return JsonSerializer.Deserialize<HotkeyConfig>(body, LightingJson.Options);
        if (!root.Any(p => string.Equals(p.Key, "globalBindings", StringComparison.OrdinalIgnoreCase)))
            root["globalBindings"] = JsonSerializer.SerializeToNode(current.GlobalBindings ?? [], LightingJson.Options);
        return root.Deserialize<HotkeyConfig>(LightingJson.Options);
    }

    private void MapRoutes(WebApplication app)
    {
        app.MapGet("/", (HttpContext ctx) =>
        {
            if (!_serveUi) return Results.NotFound();
            var index = LoadText("index.html")?.Replace("__TOKEN__", _token);
            if (index == null) return Results.NotFound();
            ctx.Response.Headers["Cache-Control"] = "no-store";
            return Results.Text(index, "text/html; charset=utf-8");
        });

        app.MapGet("/api/version", () =>
        {
            var version = typeof(TopLapRgbServer).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
            return Results.Text(JsonSerializer.Serialize(new { version }, LightingJson.Options), "application/json; charset=utf-8");
        });

        app.MapGet("/api/state", () =>
        {
            var layout = _runtime.Layout;
            var state = _runtime.GetStateSnapshot();
            var firmware = _runtime.Firmware.State;
            var payload = new
            {
                layout = new
                {
                    id = layout.Id,
                    name = layout.Name,
                    width = layout.Width,
                    height = layout.Height,
                    zones = layout.Zones.Select(z => new { id = z.Id, name = z.Name }),
                    leds = layout.Leds.Select(l => new { index = l.Index, id = l.Id, label = l.Label, x = l.X, y = l.Y, width = l.Width, height = l.Height, zone = l.Zone }),
                },
                effects = _runtime.Effects.Select(e => new { id = e.Id, name = e.Name, minCap = e.MinCap, schema = e.Schema }),
                firmware,
                hardwareAttached = _runtime.HardwareAttached,
                hardwareFaulted = _runtime.HardwareFaulted,
                leaseWarning = _options.LeaseWarning ?? "",
                capabilities = new
                {
                    audioAvailable = _options.Audio != null,
                    screenAvailable = _options.Screen != null,
                    telemetryAvailable = _options.Telemetry != null,
                    firmwareRead = firmware.CanRead,
                    firmwarePersist = firmware.CanWritePersist,
                },
                state,
            };
            return Results.Text(JsonSerializer.Serialize(payload, LightingJson.Options), "application/json; charset=utf-8");
        });

        app.MapPost("/api/state", async (HttpContext ctx) =>
        {
            if (!Authorized(ctx)) return Results.StatusCode(403);
            if (ctx.Request.ContentLength is long declared && declared > MaxStateBodyBytes)
                return Results.StatusCode(413);
            try
            {
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                int read;
                while ((read = await ctx.Request.Body.ReadAsync(chunk.AsMemory(), ctx.RequestAborted).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > MaxStateBodyBytes) return Results.StatusCode(413);
                    buffer.Write(chunk, 0, read);
                }
                buffer.Position = 0;
                var next = await JsonSerializer.DeserializeAsync<LightingState>(buffer, LightingJson.Options).ConfigureAwait(false);
                if (next == null) return Results.BadRequest();
                next.Layers ??= new List<LayerState>();
                next.Layers = next.Layers.Where(l => l != null).ToList();
                _runtime.ApplyState(next);
                return Results.Ok();
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }
        });

        app.MapPost("/api/trigger", async (HttpContext ctx) =>
        {
            if (!Authorized(ctx)) return Results.StatusCode(403);
            try
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.Body).ConfigureAwait(false);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return Results.Ok();
                if (doc.RootElement.TryGetProperty("releaseAll", out var ra) && ra.ValueKind == JsonValueKind.True)
                {
                    _runtime.ReleaseAll();
                    return Results.Ok();
                }
                if (doc.RootElement.TryGetProperty("led", out var el) && el.TryGetInt32(out int led))
                {
                    bool pressed = !(doc.RootElement.TryGetProperty("pressed", out var p) && p.ValueKind == JsonValueKind.False);
                    _runtime.Trigger(led, pressed);
                }
                return Results.Ok();
            }
            catch (JsonException)
            {
                return Results.BadRequest();
            }
        });

        app.MapPost("/api/firmware/preset", async (HttpContext ctx) =>
        {
            if (!Authorized(ctx)) return Results.StatusCode(403);
            if (ctx.Request.ContentLength is long declared && declared > MaxControlBodyBytes)
                return Results.StatusCode(413);
            byte[]? body;
            try
            {
                body = await ReadBodyAsync(ctx.Request, MaxControlBodyBytes, ctx.RequestAborted).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                return Results.StatusCode(413);
            }
            if (body == null) return Results.BadRequest();
            string? presetId = null;
            bool persist = false;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return ControlError(400, "invalid_request", "请求体必须是 JSON 对象");
                if (!doc.RootElement.TryGetProperty("presetId", out var presetEl) || presetEl.ValueKind != JsonValueKind.String)
                    return ControlError(400, "invalid_request", "缺少 presetId");
                presetId = presetEl.GetString();
                if (string.IsNullOrWhiteSpace(presetId))
                    return ControlError(400, "invalid_request", "presetId 不能为空");
                if (doc.RootElement.TryGetProperty("persist", out var persistEl))
                {
                    if (persistEl.ValueKind != JsonValueKind.True && persistEl.ValueKind != JsonValueKind.False)
                        return ControlError(400, "invalid_request", "persist 必须是布尔值");
                    persist = persistEl.ValueKind == JsonValueKind.True;
                }
            }
            catch (JsonException)
            {
                return ControlError(400, "invalid_request", "请求体不是有效 JSON");
            }

            var status = _runtime.SwitchFirmwarePreset(presetId!, persist);
            return status switch
            {
                FirmwareOperationStatus.Ok => Results.Text(JsonSerializer.Serialize(new { presetId, persist }, LightingJson.Options), "application/json; charset=utf-8"),
                FirmwareOperationStatus.Unavailable => ControlError(409, "firmware_unavailable", "未检测到兼容硬件，固件预设不可用"),
                FirmwareOperationStatus.PresetNotFound => ControlError(404, "preset_not_found", $"未知固件预设：{presetId}"),
                FirmwareOperationStatus.PersistUnavailable => ControlError(409, "persist_unavailable", "当前硬件不支持写入闪存存档"),
                _ => ControlError(409, "switch_failed", "固件预设切换失败"),
            };
        });

        app.MapPost("/api/firmware/save", async (HttpContext ctx) =>
        {
            if (!Authorized(ctx)) return Results.StatusCode(403);
            if (ctx.Request.ContentLength is long declared && declared > MaxControlBodyBytes)
                return Results.StatusCode(413);
            byte[]? body;
            try
            {
                body = await ReadBodyAsync(ctx.Request, MaxControlBodyBytes, ctx.RequestAborted).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                return Results.StatusCode(413);
            }
            if (body == null) return Results.BadRequest();
            bool persist = false;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return ControlError(400, "invalid_request", "请求体必须是 JSON 对象");
                if (doc.RootElement.TryGetProperty("persist", out var persistEl))
                {
                    if (persistEl.ValueKind != JsonValueKind.True && persistEl.ValueKind != JsonValueKind.False)
                        return ControlError(400, "invalid_request", "persist 必须是布尔值");
                    persist = persistEl.ValueKind == JsonValueKind.True;
                }
            }
            catch (JsonException)
            {
                return ControlError(400, "invalid_request", "请求体不是有效 JSON");
            }
            var status = _runtime.SaveFirmwareFrame(persist);
            return status switch
            {
                FirmwareOperationStatus.Ok => Results.Text(JsonSerializer.Serialize(new { persist }, LightingJson.Options), "application/json; charset=utf-8"),
                FirmwareOperationStatus.Unavailable => ControlError(409, "firmware_unavailable", "未检测到兼容硬件，无法写入固件"),
                FirmwareOperationStatus.PersistUnavailable => ControlError(409, "persist_unavailable", "当前硬件不支持写入闪存存档"),
                _ => ControlError(409, "save_failed", "当前画面写入固件失败"),
            };
        });

        app.MapGet("/api/hotkeys", () =>
        {
            var config = _runtime.GetHotkeys();
            return Results.Text(JsonSerializer.Serialize(config, LightingJson.Options), "application/json; charset=utf-8");
        });

        app.MapPost("/api/hotkeys", async (HttpContext ctx) =>
        {
            if (!Authorized(ctx)) return Results.StatusCode(403);
            if (ctx.Request.ContentLength is long declared && declared > MaxControlBodyBytes)
                return Results.StatusCode(413);
            byte[]? body;
            try
            {
                body = await ReadBodyAsync(ctx.Request, MaxControlBodyBytes, ctx.RequestAborted).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                return Results.StatusCode(413);
            }
            if (body == null) return Results.BadRequest();
            HotkeyConfig? config;
            try
            {
                config = ParseHotkeyConfigRequest(body, _runtime.GetHotkeys());
            }
            catch (JsonException)
            {
                return ControlError(400, "invalid_request", "热键配置 JSON 无效");
            }
            if (config == null) return ControlError(400, "invalid_request", "热键配置不能为空");
            HotkeyConfig applied;
            try
            {
                applied = await _runtime.ApplyHotkeysAsync(config).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return ControlError(500, "hotkey_apply_failed", $"热键配置应用失败：{ex.GetType().Name} {ex.Message}");
            }
            _options.HotkeysChanged?.Invoke(applied);
            return Results.Text(JsonSerializer.Serialize(applied, LightingJson.Options), "application/json; charset=utf-8");
        });

        app.Map("/ws", async (HttpContext ctx) =>
        {
            if (!AuthorizedOrigin(ctx) || !TokenMatches(ctx.Request.Query["token"].ToString()))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 400;
                return;
            }
            using var socket = await ctx.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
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
                await socket.CloseAsync(WebSocketCloseStatus.EndpointUnavailable, null, CancellationToken.None).ConfigureAwait(false);
                return;
            }
            client.Kick();
            _runtime.NotifyUserActivity();
            var pump = client.RunAsync(RemoveClient);
            var buffer = new byte[512];
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(buffer, CancellationToken.None).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                }
            }
            catch (WebSocketException)
            {
            }
            finally
            {
                RemoveClient(client);
                client.Close();
                try { await pump.ConfigureAwait(false); }
                catch { }
            }
        });

        if (_serveUi)
        {
            app.MapGet("/{**path}", (HttpContext ctx) =>
            {
                string path = (ctx.Request.RouteValues["path"] as string ?? "").Replace('\\', '/').TrimStart('/');
                if (path.Length == 0) return Results.NotFound();
                string key = path.Replace('/', '.');
                if (!ResourceMap.Value.TryGetValue(key, out string? resource)) return Results.NotFound();
                var stream = typeof(TopLapRgbServer).Assembly.GetManifestResourceStream(resource);
                if (stream == null) return Results.NotFound();
                return Results.Stream(stream, ContentType(path));
            });
        }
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
        BroadcastEvent(JsonSerializer.Serialize(new { type = "state-dirty", reason }, LightingJson.Options));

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
        BroadcastEvent(JsonSerializer.Serialize(new { type = "hw-event", level, message }, LightingJson.Options));
    }

    private void BroadcastEvent(string json)
    {
        byte[] text = Encoding.UTF8.GetBytes(json);
        var payload = new byte[text.Length + 1];
        payload[0] = 0x02;
        Buffer.BlockCopy(text, 0, payload, 1, text.Length);
        WsClient[] targets;
        lock (_gate)
        {
            if (_clients.Count == 0) return;
            foreach (var client in _clients) client.EnqueueEvent(payload);
            targets = _clients.ToArray();
        }
        foreach (var client in targets) client.Kick();
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await request.Body.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes) throw new InvalidDataException();
            buffer.Write(chunk, 0, read);
        }
        return buffer.Length == 0 ? null : buffer.ToArray();
    }

    private static IResult ControlError(int statusCode, string error, string message) =>
        Results.Json(new { error, message }, LightingJson.Options, statusCode: statusCode);

    private void RemoveClient(WsClient client)
    {
        lock (_gate)
        {
            if (_clients.Remove(client)) Interlocked.Decrement(ref _clientCount);
        }
    }

    private bool Authorized(HttpContext ctx)
    {
        if (!TokenMatches(ctx.Request.Headers["X-Token"].ToString())) return false;
        return AuthorizedOrigin(ctx);
    }

    private bool TokenMatches(string supplied) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), _tokenBytes);

    private static bool AuthorizedOrigin(HttpContext ctx)
    {
        string origin = ctx.Request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin)) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && (uri.Host == "127.0.0.1" || uri.Host == "localhost")
            && ctx.Request.Host.Port == uri.Port;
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
        ".html" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".ico" => "image/x-icon",
        ".woff2" => "font/woff2",
        ".woff" => "font/woff",
        ".json" => "application/json; charset=utf-8",
        _ => "application/octet-stream",
    };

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

        public async Task RunAsync(Action<WsClient> onClosed)
        {
            try
            {
                while (Volatile.Read(ref _closed) == 0)
                {
                    await _signal.WaitAsync().ConfigureAwait(false);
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
                        await _socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Binary, true, CancellationToken.None).ConfigureAwait(false);
                    if (frame != null)
                        await _socket.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, CancellationToken.None).ConfigureAwait(false);
                    if (_socket.State != WebSocketState.Open) break;
                }
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException)
            {
            }
            finally
            {
                onClosed(this);
                if (_socket.State == WebSocketState.Open)
                {
                    try { await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None).ConfigureAwait(false); }
                    catch { }
                }
            }
        }
    }
}
