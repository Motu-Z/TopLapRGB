using System.Net.Sockets;
using System.Text.Json;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbServer
{
    private bool StartupSupported => _options.StartupEnabled != null && _options.SetStartup != null;

    private async Task HandleGetStartupAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!StartupSupported)
        {
            await WriteStartupAsync(stream, supported: false, enabled: false, cancellationToken).ConfigureAwait(false);
            return;
        }
        try
        {
            await WriteStartupAsync(stream, supported: true, enabled: _options.StartupEnabled!(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Report("读取开机自启动状态失败：" + ex.GetType().Name + " " + ex.Message, LogSeverity.Warn);
            await WriteControlErrorAsync(stream, 500, "startup_read_failed", "读取开机自启动状态失败", cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandlePostStartupAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        if (!StartupSupported)
        {
            await WriteControlErrorAsync(stream, 400, "startup_unsupported", "当前版本不支持开机自启动设置", cancellationToken).ConfigureAwait(false);
            return;
        }
        var (body, status) = await TryReadBodyAsync(stream, req, MaxControlBodyBytes, cancellationToken).ConfigureAwait(false);
        if (status != 0) { await WriteStatusAsync(stream, status, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_request", "缺少请求体", cancellationToken).ConfigureAwait(false);
            return;
        }
        bool enabled;
        try
        {
            var request = JsonSerializer.Deserialize(body, HostJsonContext.Default.StartupRequest);
            if (request == null)
            {
                await WriteControlErrorAsync(stream, 400, "invalid_request", "请求体不能为空", cancellationToken).ConfigureAwait(false);
                return;
            }
            enabled = request.Enabled;
        }
        catch (JsonException)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_json", "请求体 JSON 无效", cancellationToken).ConfigureAwait(false);
            return;
        }
        try
        {
            bool ok = _options.SetStartup!(enabled);
            if (!ok)
            {
                await WriteControlErrorAsync(stream, 500, "startup_update_failed", "设置开机自启动失败", cancellationToken).ConfigureAwait(false);
                return;
            }
            await WriteStartupAsync(stream, supported: true, enabled: _options.StartupEnabled!(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Report("设置开机自启动失败：" + ex.GetType().Name + " " + ex.Message, LogSeverity.Warn);
            await WriteControlErrorAsync(stream, 500, "startup_update_failed", "设置开机自启动失败", cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task WriteStartupAsync(NetworkStream stream, bool supported, bool enabled, CancellationToken cancellationToken)
    {
        string body = JsonSerializer.Serialize(new StartupPayload(supported, enabled), HostJsonContext.Default.StartupPayload);
        return WriteTextAsync(stream, 200, body, JsonContentType, "no-store", cancellationToken);
    }
}
