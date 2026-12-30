using System.Net.Sockets;
using System.Text.Json;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbServer
{
    private static bool TryReadIntInRange(JsonElement el, int min, int max, out int value)
    {
        value = 0;
        return el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value) && value >= min && value <= max;
    }

    private static bool TryReadFirmwareColors(JsonElement el, out IReadOnlyList<RgbColor>? colors, out string error)
    {
        colors = null;
        error = "";
        if (el.ValueKind != JsonValueKind.Array)
        {
            error = "colors 必须是颜色数组";
            return false;
        }
        int length = el.GetArrayLength();
        if (length == 0)
        {
            error = "colors 不能为空";
            return false;
        }
        if (length > 7)
        {
            error = "colors 最多 7 项";
            return false;
        }
        var list = new List<RgbColor>(length);
        int index = 0;
        foreach (var item in el.EnumerateArray())
        {
            if (!TryReadFirmwareColor(item, out var color))
            {
                error = $"colors[{index}] 必须是 {{r,g,b}} 对象或十六进制颜色字符串";
                return false;
            }
            list.Add(color);
            index++;
        }
        colors = list;
        return true;
    }

    private static bool TryReadFirmwareColor(JsonElement el, out RgbColor color)
    {
        color = default;
        if (el.ValueKind == JsonValueKind.String) return RgbColor.TryFromHex(el.GetString(), out color);
        if (el.ValueKind != JsonValueKind.Object) return false;
        if (!TryGetPropertyIgnoreCase(el, "r", out var rEl) || !TryGetPropertyIgnoreCase(el, "g", out var gEl) || !TryGetPropertyIgnoreCase(el, "b", out var bEl))
            return false;
        if (!TryReadByte(rEl, out byte r) || !TryReadByte(gEl, out byte g) || !TryReadByte(bEl, out byte b)) return false;
        color = new RgbColor(r, g, b);
        return true;
    }

    private static bool TryReadByte(JsonElement el, out byte value)
    {
        value = 0;
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out int raw) || raw is < 0 or > 255) return false;
        value = (byte)raw;
        return true;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (!string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = prop.Value;
            return true;
        }
        value = default;
        return false;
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
        FirmwareEffectParams? options = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体必须是 JSON 对象", cancellationToken).ConfigureAwait(false);
                return;
            }
            if (!root.TryGetProperty("presetId", out var presetEl) || presetEl.ValueKind != JsonValueKind.String)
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
            if (!TryReadOptionalDeviceKey(root, out deviceKey, out bool validKey))
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "deviceKey 必须是字符串", cancellationToken).ConfigureAwait(false);
                return;
            }
            if (root.TryGetProperty("persist", out var persistEl))
            {
                if (persistEl.ValueKind != JsonValueKind.True && persistEl.ValueKind != JsonValueKind.False)
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "persist 必须是布尔值", cancellationToken).ConfigureAwait(false);
                    return;
                }
                persist = persistEl.ValueKind == JsonValueKind.True;
            }
            int? brightness = null, speed = null, direction = null;
            if (root.TryGetProperty("brightness", out var brightnessEl))
            {
                if (!TryReadIntInRange(brightnessEl, 0, 100, out int value))
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "brightness 必须是 0–100 的整数", cancellationToken).ConfigureAwait(false);
                    return;
                }
                brightness = value;
            }
            if (root.TryGetProperty("speed", out var speedEl))
            {
                if (!TryReadIntInRange(speedEl, 1, 10, out int value))
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "speed 必须是 1–10 的整数", cancellationToken).ConfigureAwait(false);
                    return;
                }
                speed = value;
            }
            if (root.TryGetProperty("direction", out var directionEl))
            {
                if (!TryReadIntInRange(directionEl, 0, 4, out int value))
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "direction 必须是 0–4 的整数", cancellationToken).ConfigureAwait(false);
                    return;
                }
                direction = value;
            }
            IReadOnlyList<RgbColor>? colors = null;
            if (root.TryGetProperty("colors", out var colorsEl))
            {
                if (!TryReadFirmwareColors(colorsEl, out colors, out string colorError))
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", colorError, cancellationToken).ConfigureAwait(false);
                    return;
                }
            }
            bool? mix = null;
            if (root.TryGetProperty("mix", out var mixEl))
            {
                if (mixEl.ValueKind != JsonValueKind.True && mixEl.ValueKind != JsonValueKind.False)
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "mix 必须是布尔值", cancellationToken).ConfigureAwait(false);
                    return;
                }
                mix = mixEl.ValueKind == JsonValueKind.True;
            }
            if (brightness != null || speed != null || direction != null || colors != null || mix != null)
                options = new FirmwareEffectParams(brightness, speed, direction, colors, mix);
        }
        catch (JsonException)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体不是有效 JSON", cancellationToken).ConfigureAwait(false);
            return;
        }

        var status = _runtime.SwitchFirmwarePreset(deviceKey, presetId!, options, persist);
        switch (status)
        {
            case FirmwareOperationStatus.Ok:
                var applied = _runtime.GetFirmwareState(deviceKey)?.CurrentParams ?? options;
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(new FirmwarePresetPayload(presetId!, persist, applied), HostJsonContext.Default.FirmwarePresetPayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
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
            case FirmwareOperationStatus.CustomFrameRequired:
                await WriteControlErrorAsync(stream, 400, "custom_frame_required", "自定义静态画面请通过 /api/firmware/save 提交 keyColors", cancellationToken).ConfigureAwait(false);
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
        string? deviceKey = null;
        IReadOnlyList<RgbColor>? keyColors = null;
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
            if (doc.RootElement.TryGetProperty("keyColors", out var keyColorsEl))
            {
                if (keyColorsEl.ValueKind != JsonValueKind.Array)
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "keyColors 必须是颜色数组", cancellationToken).ConfigureAwait(false);
                    return;
                }
                int length = keyColorsEl.GetArrayLength();
                if (length == 0)
                {
                    await WriteControlErrorAsync(stream, 400, "invalid_request", "keyColors 不能为空", cancellationToken).ConfigureAwait(false);
                    return;
                }
                var list = new List<RgbColor>(length);
                int index = 0;
                foreach (var item in keyColorsEl.EnumerateArray())
                {
                    if (!TryReadFirmwareColor(item, out var color))
                    {
                        await WriteControlErrorAsync(stream, 400, "invalid_request", $"keyColors[{index}] 必须是 {{r,g,b}} 对象或十六进制颜色字符串", cancellationToken).ConfigureAwait(false);
                        return;
                    }
                    list.Add(color);
                    index++;
                }
                keyColors = list;
            }
        }
        catch (JsonException)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体不是有效 JSON", cancellationToken).ConfigureAwait(false);
            return;
        }

        var status = _runtime.SaveFirmwareFrame(deviceKey, persist, keyColors);
        switch (status)
        {
            case FirmwareOperationStatus.Ok:
                await WriteTextAsync(stream, 200, JsonSerializer.Serialize(new FirmwareSavePayload(persist), HostJsonContext.Default.FirmwareSavePayload), JsonContentType, null, cancellationToken).ConfigureAwait(false);
                break;
            case FirmwareOperationStatus.KeyCountMismatch:
                await WriteControlErrorAsync(stream, 400, "invalid_request", "keyColors 数量必须与设备键位数量一致", cancellationToken).ConfigureAwait(false);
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
}
