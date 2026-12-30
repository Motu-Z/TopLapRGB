using System.Net.Sockets;
using System.Text.Json;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbServer
{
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
}
