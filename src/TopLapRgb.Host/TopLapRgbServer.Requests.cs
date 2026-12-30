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

public sealed partial class TopLapRgbServer
{
    private static DeviceCapabilities ResolveCapabilities(
        DeviceCapabilities raw,
        string deviceKey,
        IReadOnlyList<LightEffect> effects,
        bool audioAvailable,
        bool screenAvailable,
        bool telemetryAvailable)
    {
        string[] supported = EffectSupport.Resolve(effects, raw, audioAvailable, screenAvailable, telemetryAvailable);
        Dictionary<string, EffectParamSupport>? effectParams = null;
        if (raw.EffectParams is { Count: > 0 })
        {
            var allowed = new HashSet<string>(supported, StringComparer.Ordinal);
            effectParams = new Dictionary<string, EffectParamSupport>(StringComparer.Ordinal);
            foreach (var (key, value) in raw.EffectParams)
                if (allowed.Contains(key)) effectParams[key] = value;
            if (effectParams.Count == 0) effectParams = null;
        }
        return raw with
        {
            DefaultCoordRect = raw.DefaultCoordRect ?? new CoordRect(),
            DefaultName = string.IsNullOrWhiteSpace(raw.DefaultName) ? deviceKey : raw.DefaultName,
            SupportedEffects = supported,
            EffectParams = effectParams,
        };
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
                var views = _runtime.GetDeviceViews();
                var global = _runtime.GetGlobalStateSnapshot();
                bool audioAvailable = _options.Audio != null;
                bool screenAvailable = _options.Screen != null;
                bool telemetryAvailable = _options.Telemetry != null;
                var capabilities = new CapabilitiesPayload(
                    audioAvailable,
                    screenAvailable,
                    telemetryAvailable,
                    _options.Screen is IScreenBackendInfo info ? info.Backend : _options.ScreenBackend ?? (_options.Screen != null ? "DXGI" : "None"),
                    _runtime.KnownAcpiKeys.ToArray());
                var effects = _runtime.Effects;
                var devices = views.Select(v => new DeviceStateResponsePayload(
                    v.DevIdx,
                    v.DeviceKey,
                    v.DriverId,
                    v.Attached,
                    v.Faulted,
                    v.LeaseWarning,
                    ResolveCapabilities(v.Capabilities, v.DeviceKey, effects, audioAvailable, screenAvailable, telemetryAvailable),
                    v.Firmware.State,
                    v.Tuning,
                    ToLayoutPayload(v.Layout),
                    v.State,
                    v.NativeColor,
                    v.NativeEffect)).ToArray();
                var payload = new StateResponsePayload(
                    _runtime.TopologyEpoch,
                    _runtime.PowerEnv.ToString(),
                    new ServerPayload(_options.PreferredPort, _port, _portFallback),
                    capabilities,
                    global,
                    _runtime.Effects.Select(e => new EffectPayload(e.Id, e.Name, e.MinCap, e.Schema)).ToArray(),
                    devices,
                    GetUnadaptedDevices());
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(payload, HostJsonContext.Default.StateResponsePayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
                return;
            }
            case "/api/hotkeys":
            {
                var config = _runtime.GetHotkeys();
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(config, HostJsonContext.Default.HotkeyConfig), JsonContentType, null, cancellationToken).ConfigureAwait(false);
                return;
            }
            case "/api/calibration/layouts":
            {
                var list = new List<CalibrationLayoutSummaryPayload>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in LayoutLibrary.LoadBuiltIn())
                {
                    if (seen.Add(item.Id)) list.Add(new CalibrationLayoutSummaryPayload(item.Id, item.Name));
                }
                foreach (var view in _runtime.GetDeviceViews())
                {
                    if (seen.Add(view.Layout.Id)) list.Add(new CalibrationLayoutSummaryPayload(view.Layout.Id, view.Layout.Name));
                }
                if (_runtime.CalibrationLayout is { } calibration && seen.Add(calibration.Id))
                    list.Add(new CalibrationLayoutSummaryPayload(calibration.Id, calibration.Name));
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(list, HostJsonContext.Default.ListCalibrationLayoutSummaryPayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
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
        if (TryMatchDeviceStatePath(req.Path, out string rawKey))
        {
            await HandlePostDeviceStateAsync(stream, req, rawKey, cancellationToken).ConfigureAwait(false);
            return;
        }
        switch (req.Path)
        {
            case "/api/state/global":
                await HandlePostGlobalStateAsync(stream, req, cancellationToken).ConfigureAwait(false);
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
            case "/api/firmware/tuning":
                await HandlePostFirmwareTuningAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            case "/api/hardware/reconnect":
                await HandlePostHardwareReconnectAsync(stream, req, cancellationToken).ConfigureAwait(false);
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
            case "/api/calibration/layout":
                await HandlePostCalibrationLayoutAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            case "/api/calibration/stop":
                await HandlePostCalibrationStopAsync(stream, req, cancellationToken).ConfigureAwait(false);
                return;
            default:
                await WriteStatusAsync(stream, 404, cancellationToken).ConfigureAwait(false);
                return;
        }
    }

    private static bool TryMatchDeviceStatePath(string path, out string rawKey)
    {
        const string prefix = "/api/devices/";
        const string suffix = "/state";
        if (path.StartsWith(prefix, StringComparison.Ordinal)
            && path.EndsWith(suffix, StringComparison.Ordinal)
            && path.Length > prefix.Length + suffix.Length)
        {
            rawKey = path[prefix.Length..^suffix.Length];
            return true;
        }
        rawKey = "";
        return false;
    }

    private async Task HandlePostGlobalStateAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, status) = await TryReadBodyAsync(stream, req, MaxStateBodyBytes, cancellationToken).ConfigureAwait(false);
        if (status != 0) { await WriteStatusAsync(stream, status, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "缺少请求体", cancellationToken).ConfigureAwait(false);
            return;
        }
        try
        {
            var next = JsonSerializer.Deserialize(body, HostJsonContext.Default.GlobalLightingState);
            if (next == null)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体不能为空", cancellationToken).ConfigureAwait(false);
                return;
            }
            _runtime.ApplyGlobalState(next);
            await WriteStatusAsync(stream, 200, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_json", "请求体 JSON 无效", cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandlePostDeviceStateAsync(NetworkStream stream, HttpRequestData req, string rawKey, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        string deviceKey;
        try { deviceKey = Uri.UnescapeDataString(rawKey); }
        catch (UriFormatException)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "deviceKey 编码无效", cancellationToken).ConfigureAwait(false);
            return;
        }
        var (body, status) = await TryReadBodyAsync(stream, req, MaxStateBodyBytes, cancellationToken).ConfigureAwait(false);
        if (status != 0) { await WriteStatusAsync(stream, status, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "缺少请求体", cancellationToken).ConfigureAwait(false);
            return;
        }
        DeviceLightingState? next;
        try
        {
            next = JsonSerializer.Deserialize(body, HostJsonContext.Default.DeviceLightingState);
        }
        catch (JsonException)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_json", "请求体 JSON 无效", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (next == null)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体不能为空", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!_runtime.ApplyDeviceState(deviceKey, next))
        {
            await WriteControlErrorAsync(stream, 404, "device_not_found", $"未找到设备：{deviceKey}", cancellationToken).ConfigureAwait(false);
            return;
        }
        await WriteStatusAsync(stream, 200, cancellationToken).ConfigureAwait(false);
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

    private static bool TryReadOptionalDeviceKey(JsonElement root, out string? deviceKey, out bool valid)
    {
        deviceKey = null;
        valid = true;
        if (!root.TryGetProperty("deviceKey", out var el)) return true;
        if (el.ValueKind == JsonValueKind.Null) return true;
        if (el.ValueKind != JsonValueKind.String)
        {
            valid = false;
            return false;
        }
        string? value = el.GetString();
        deviceKey = string.IsNullOrWhiteSpace(value) ? null : value;
        return true;
    }

    private async Task HandlePostFirmwarePresetAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, readStatus) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (readStatus != 0) { await WriteStatusAsync(stream, readStatus, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false); return; }
        string? presetId = null;
        string? deviceKey = null;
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
            if (!TryReadOptionalDeviceKey(doc.RootElement, out deviceKey, out bool validKey))
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "deviceKey 必须是字符串", cancellationToken).ConfigureAwait(false);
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

        var status = _runtime.SwitchFirmwarePreset(deviceKey, presetId!, persist);
        switch (status)
        {
            case FirmwareOperationStatus.Ok:
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(new FirmwarePresetPayload(presetId!, persist), HostJsonContext.Default.FirmwarePresetPayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.DeviceNotFound:
                await WriteControlErrorAsync(stream, 404, "device_not_found", $"未找到设备：{deviceKey}", cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.Unavailable:
                await WriteControlErrorAsync(stream, 409, "firmware_unavailable", "当前设备无固件预设控制能力", cancellationToken).ConfigureAwait(false);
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

    private async Task HandlePostHardwareReconnectAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, readStatus) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (readStatus != 0) { await WriteStatusAsync(stream, readStatus, cancellationToken).ConfigureAwait(false); return; }
        string? deviceKey = null;
        if (body != null && body.Length > 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体必须是 JSON 对象", cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (!TryReadOptionalDeviceKey(doc.RootElement, out deviceKey, out bool validKey) || !validKey)
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "deviceKey 必须是字符串", cancellationToken).ConfigureAwait(false);
                    return;
                }
            }
            catch (JsonException)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体不是有效 JSON", cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        var status = _runtime.RequestHardwareReconnect(deviceKey);
        switch (status)
        {
            case FirmwareOperationStatus.Ok:
                await WriteStatusAsync(stream, 200, cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.DeviceNotFound:
                await WriteControlErrorAsync(stream, 404, "device_not_found", $"未找到设备：{deviceKey}", cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.Unavailable:
                await WriteControlErrorAsync(stream, 409, "reconnect_unavailable", "当前环境不支持硬件重连", cancellationToken).ConfigureAwait(false);
                break;
            default:
                await WriteControlErrorAsync(stream, 409, "reconnect_failed", "硬件重连请求失败", cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task HandlePostFirmwareTuningAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, readStatus) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (readStatus != 0) { await WriteStatusAsync(stream, readStatus, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteStatusAsync(stream, 400, cancellationToken).ConfigureAwait(false); return; }
        string? deviceKey = null;
        int? brightness = null;
        int? speed = null;
        string? color = null;
        bool? mix = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体必须是 JSON 对象", cancellationToken).ConfigureAwait(false);
                return;
            }
            if (!TryReadOptionalDeviceKey(doc.RootElement, out deviceKey, out bool validKey) || !validKey)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "deviceKey 必须是字符串", cancellationToken).ConfigureAwait(false);
                return;
            }
            if (doc.RootElement.TryGetProperty("brightness", out var brightnessEl))
            {
                if (brightnessEl.ValueKind != JsonValueKind.Number || !brightnessEl.TryGetInt32(out int value))
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "brightness 必须是整数档位", cancellationToken).ConfigureAwait(false);
                    return;
                }
                brightness = value;
            }
            if (doc.RootElement.TryGetProperty("speed", out var speedEl))
            {
                if (speedEl.ValueKind != JsonValueKind.Number || !speedEl.TryGetInt32(out int value))
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "speed 必须是整数档位", cancellationToken).ConfigureAwait(false);
                    return;
                }
                speed = value;
            }
            if (doc.RootElement.TryGetProperty("color", out var colorEl))
            {
                if (colorEl.ValueKind != JsonValueKind.String)
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "color 必须是 #RRGGBB 字符串", cancellationToken).ConfigureAwait(false);
                    return;
                }
                color = colorEl.GetString();
                if (string.IsNullOrWhiteSpace(color))
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "color 不能为空", cancellationToken).ConfigureAwait(false);
                    return;
                }
            }
            if (doc.RootElement.TryGetProperty("mix", out var mixEl))
            {
                if (mixEl.ValueKind != JsonValueKind.True && mixEl.ValueKind != JsonValueKind.False)
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "mix 必须是布尔值", cancellationToken).ConfigureAwait(false);
                    return;
                }
                mix = mixEl.ValueKind == JsonValueKind.True;
            }
        }
        catch (JsonException)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体不是有效 JSON", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!brightness.HasValue && !speed.HasValue && color == null && !mix.HasValue)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "缺少可调参数", cancellationToken).ConfigureAwait(false);
            return;
        }

        var status = _runtime.SetFirmwareTuning(deviceKey, brightness, speed, color, mix);
        switch (status)
        {
            case FirmwareOperationStatus.Ok:
                await WriteStatusAsync(stream, 200, cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.DeviceNotFound:
                await WriteControlErrorAsync(stream, 404, "device_not_found", $"未找到设备：{deviceKey}", cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.InvalidArgument:
                await WriteControlErrorAsync(stream, 400, "invalid_request", "参数值无效或超出范围", cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.Unavailable:
                await WriteControlErrorAsync(stream, 409, "firmware_unavailable", "当前固件模式不支持该参数调节", cancellationToken).ConfigureAwait(false);
                break;
            default:
                await WriteControlErrorAsync(stream, 409, "tuning_failed", "固件参数写入失败", cancellationToken).ConfigureAwait(false);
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
        string? deviceKey = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体必须是 JSON 对象", cancellationToken).ConfigureAwait(false);
                return;
            }
            if (!TryReadOptionalDeviceKey(doc.RootElement, out deviceKey, out _))
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "deviceKey 必须是字符串", cancellationToken).ConfigureAwait(false);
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

        var status = _runtime.SaveFirmwareFrame(deviceKey, persist);
        switch (status)
        {
            case FirmwareOperationStatus.Ok:
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(new FirmwareSavePayload(persist), HostJsonContext.Default.FirmwareSavePayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.DeviceNotFound:
                await WriteControlErrorAsync(stream, 404, "device_not_found", $"未找到设备：{deviceKey}", cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.Unavailable:
                await WriteControlErrorAsync(stream, 409, "firmware_unavailable", "当前设备无固件写入能力", cancellationToken).ConfigureAwait(false);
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
        WsClient? client = null;
        bool stopping;
        lock (_gate)
        {
            stopping = _stopping;
            if (!stopping)
            {
                client = new WsClient(socket, _deviceLedCounts, _topologyEpoch);
                for (int i = 0; i < _deviceLedCounts.Length; i++)
                    if (_hasLatestFrames[i]) client.CopyFrame(i, _topologyEpoch, _latestFrames[i]);
                _clients.Add(client);
                Interlocked.Increment(ref _clientCount);
            }
        }
        if (stopping || client == null)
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

    private void OnFrameRendered(int devIdx, int epoch, ReadOnlyMemory<RgbColor> frame)
    {
        WsClient[] targets;
        lock (_gate)
        {
            if ((uint)devIdx < (uint)_latestFrames.Length && _latestFrames[devIdx].Length == frame.Length)
            {
                frame.Span.CopyTo(_latestFrames[devIdx]);
                _hasLatestFrames[devIdx] = true;
            }
            if (_clients.Count == 0) return;
            foreach (var client in _clients) client.CopyFrame(devIdx, epoch, frame.Span);
            targets = _clients.ToArray();
        }
        foreach (var client in targets) client.Kick();
    }

    private void OnDevicesChanged(int epoch)
    {
        InvalidateUnadaptedDevices();
        var views = _runtime.GetDeviceViews();
        int[] counts = views.Select(v => v.Layout.Leds.Length).ToArray();
        WsClient[] targets;
        lock (_gate)
        {
            _topologyEpoch = epoch;
            _deviceLedCounts = counts;
            _latestFrames = new RgbColor[counts.Length][];
            _hasLatestFrames = new bool[counts.Length];
            for (int i = 0; i < counts.Length; i++) _latestFrames[i] = new RgbColor[counts[i]];
            foreach (var client in _clients) client.UpdateTopology(counts, epoch);
            targets = _clients.ToArray();
        }
        foreach (var client in targets) client.Kick();
        BroadcastEvent(JsonSerializer.Serialize(new DevicesChangedEventPayload("devices-changed", epoch), HostJsonContext.Default.DevicesChangedEventPayload));
    }

    private void OnDeviceStateChanged(RuntimeDeviceStateChange change) =>
        BroadcastEvent(JsonSerializer.Serialize(
            new DeviceStateEventPayload("device-state", change.DeviceKey, change.Attached, change.Faulted, change.Reason),
            HostJsonContext.Default.DeviceStateEventPayload));

    private void OnNativeRequestChanged(string deviceKey, string color, string? effect) =>
        BroadcastEvent(JsonSerializer.Serialize(
            new NativeColorEventPayload("native-color", deviceKey, color, effect),
            HostJsonContext.Default.NativeColorEventPayload));

    private void OnStateDirty(string reason) =>
        BroadcastEvent(JsonSerializer.Serialize(new StateDirtyEventPayload("state-dirty", reason), HostJsonContext.Default.StateDirtyEventPayload));

    private void OnCalibrationChanged(CalibrationEventSnapshot snapshot) =>
        BroadcastEvent(JsonSerializer.Serialize(ToCalibrationEventPayload(snapshot, _runtime.CalibrationDeviceKey), HostJsonContext.Default.CalibrationEventPayload));

    private static async Task WriteOperationErrorAsync(
        NetworkStream stream,
        CalibrationOperationStatus status,
        string? error,
        int fallbackStatus,
        string fallbackError,
        string fallbackMessage,
        CancellationToken cancellationToken)
    {
        switch (status)
        {
            case CalibrationOperationStatus.Busy:
                await WriteControlErrorAsync(stream, 409, "calibration_busy", error ?? "其他设备正在进行校准", cancellationToken).ConfigureAwait(false);
                break;
            case CalibrationOperationStatus.DeviceNotFound:
                await WriteControlErrorAsync(stream, 404, "device_not_found", error ?? "未找到指定设备", cancellationToken).ConfigureAwait(false);
                break;
            default:
                await WriteControlErrorAsync(stream, fallbackStatus, fallbackError, error ?? fallbackMessage, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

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
        if (!_runtime.StartCalibration(request?.DeviceKey, mode.Value, out var snapshot, out var status, out string? error) || snapshot == null)
        {
            await WriteOperationErrorAsync(stream, status, error, 409, "calibration_unavailable", "无法启动校准", cancellationToken).ConfigureAwait(false);
            return;
        }
        var ev = ToCalibrationEventPayload(snapshot, _runtime.CalibrationDeviceKey ?? request?.DeviceKey);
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
        if (!_runtime.StepCalibration(request.DeviceKey, request.Action, request.Mode, request.Label, request.Index, out var snapshot, out var status, out string? error))
        {
            await WriteOperationErrorAsync(stream, status, error, 400, "calibration_step_failed", "校准操作失败", cancellationToken).ConfigureAwait(false);
            return;
        }
        var ev = ToCalibrationEventPayload(snapshot, _runtime.CalibrationDeviceKey ?? request.DeviceKey);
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
        if (!_runtime.TryExportCalibrationDetailed(request?.Note, request?.DeviceKey, out var result, out string? error) || result == null)
        {
            if (!string.IsNullOrEmpty(request?.DeviceKey) && !_runtime.IsKnownDeviceKey(request.DeviceKey))
                await WriteControlErrorAsync(stream, 404, "device_not_found", error ?? "未找到指定设备", cancellationToken).ConfigureAwait(false);
            else
                await WriteControlErrorAsync(stream, 409, "calibration_unavailable", error ?? "无法导出校准结果", cancellationToken).ConfigureAwait(false);
            return;
        }
        var resp = new CalibrationExportResponse(result.FileName, result.Markdown, result.Diff, result.LayoutPatchJson);
        await WriteTextAsync(stream, 200, JsonSerializer.Serialize(resp, HostJsonContext.Default.CalibrationExportResponse), JsonContentType, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandlePostCalibrationLayoutAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, errorStatus) = await TryReadBodyAsync(stream, req, MaxStateBodyBytes, cancellationToken).ConfigureAwait(false);
        if (errorStatus != 0) { await WriteStatusAsync(stream, errorStatus, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteControlErrorAsync(stream, 400, "invalid_json", "缺少请求体", cancellationToken).ConfigureAwait(false); return; }
        CalibrationLayoutRequest? request;
        try { request = JsonSerializer.Deserialize(body, HostJsonContext.Default.CalibrationLayoutRequest); }
        catch (JsonException) { await WriteControlErrorAsync(stream, 400, "invalid_json", "请求体 JSON 无效", cancellationToken).ConfigureAwait(false); return; }
        if (request == null)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体不能为空", cancellationToken).ConfigureAwait(false);
            return;
        }
        KeyboardLayout? layout = null;
        if (!string.IsNullOrWhiteSpace(request.LayoutJson))
        {
            try { layout = KeyboardLayout.FromJson(request.LayoutJson); }
            catch (InvalidDataException ex)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_layout", ex.Message, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (JsonException ex)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_layout", "布局 JSON 字段格式错误：" + ex.Message, cancellationToken).ConfigureAwait(false);
                return;
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.LayoutId))
        {
            string id = request.LayoutId.Trim();
            if (!LayoutLibrary.TryLoadBuiltIn(id, out layout))
            {
                var views = _runtime.GetDeviceViews();
                foreach (var view in views)
                {
                    if (!string.Equals(id, view.Layout.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    layout = view.Layout;
                    break;
                }
                if (layout == null && string.Equals(id, _runtime.CalibrationLayout?.Id, StringComparison.OrdinalIgnoreCase))
                    layout = _runtime.CalibrationLayout;
            }
        }
        if (layout == null)
        {
            await WriteControlErrorAsync(stream, 404, "layout_not_found", "未找到指定布局", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!_runtime.SelectCalibrationLayout(request.DeviceKey, layout, out var snapshot, out var status, out string? error) || snapshot == null)
        {
            await WriteOperationErrorAsync(stream, status, error, 409, "layout_unavailable", "无法切换校准布局", cancellationToken).ConfigureAwait(false);
            return;
        }
        var resp = new CalibrationLayoutResponse(ToLayoutPayload(layout), ToCalibrationEventPayload(snapshot, _runtime.CalibrationDeviceKey ?? request.DeviceKey));
        await WriteTextAsync(stream, 200, JsonSerializer.Serialize(resp, HostJsonContext.Default.CalibrationLayoutResponse), JsonContentType, null, cancellationToken).ConfigureAwait(false);
    }

    private static LayoutPayload ToLayoutPayload(KeyboardLayout layout) =>
        new(
            layout.Id,
            layout.Name,
            layout.Width,
            layout.Height,
            layout.Zones.Select(z => new ZonePayload(z.Id, z.Name)).ToArray(),
            layout.Leds.Select(l => new LedPayload(l.Index, l.Id, l.Label, l.X, l.Y, l.Width, l.Height, l.Zone)).ToArray());

    private async Task HandlePostCalibrationStopAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, errorStatus) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (errorStatus != 0) { await WriteStatusAsync(stream, errorStatus, cancellationToken).ConfigureAwait(false); return; }
        CalibrationStopRequest? request = null;
        if (body != null && body.Length > 0)
        {
            try { request = JsonSerializer.Deserialize(body, HostJsonContext.Default.CalibrationStopRequest); }
            catch (JsonException) { await WriteControlErrorAsync(stream, 400, "invalid_json", "请求体 JSON 无效", cancellationToken).ConfigureAwait(false); return; }
        }
        string? eventKey = request?.DeviceKey ?? _runtime.CalibrationDeviceKey;
        if (!_runtime.StopCalibration(request?.DeviceKey, out var snapshot, out var status, out string? error))
        {
            await WriteOperationErrorAsync(stream, status, error, 409, "calibration_unavailable", "停止校准失败", cancellationToken).ConfigureAwait(false);
            return;
        }
        var ev = ToCalibrationEventPayload(snapshot, eventKey);
        await WriteTextAsync(stream, 200, JsonSerializer.Serialize(ev, HostJsonContext.Default.CalibrationEventPayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
    }

    private static CalibrationEventPayload ToCalibrationEventPayload(CalibrationEventSnapshot snapshot, string? deviceKey) =>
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
            VerifyResults: snapshot.VerifyResults,
            LayoutId: snapshot.LayoutId,
            LayoutName: snapshot.LayoutName,
            CurrentKeyId: snapshot.CurrentKeyId,
            CurrentKeyLabel: snapshot.CurrentKeyLabel,
            KeyOverrides: snapshot.KeyOverrides == null ? null : new Dictionary<string, int>(snapshot.KeyOverrides, StringComparer.OrdinalIgnoreCase),
            Conflicts: snapshot.Conflicts,
            UnlitLayoutKeys: snapshot.UnlitLayoutKeys,
            LocalOverrides: snapshot.LocalOverrides == null ? null : new Dictionary<string, int>(snapshot.LocalOverrides, StringComparer.OrdinalIgnoreCase),
            DeviceKey: deviceKey);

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

}
