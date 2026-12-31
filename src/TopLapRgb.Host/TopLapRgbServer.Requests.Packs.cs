using System.Net.Sockets;
using System.Text.Json;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbServer
{
    private async Task HandlePostPackValidateAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, status) = await TryReadBodyAsync(stream, req, EffectPackRules.MaxBytes, cancellationToken).ConfigureAwait(false);
        if (status == 413)
        {
            await WriteControlErrorAsync(stream, 413, "pack_too_large",
                $"效果包超过大小上限（{EffectPackRules.MaxBytes / 1024} KiB）", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (status != 0) { await WriteStatusAsync(stream, status, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0)
        {
            await WriteControlErrorAsync(stream, 400, "invalid_json", "效果包内容为空", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!EffectPackValidator.TryValidate(body, out EffectPackValidationResult? result, out string errorCode, out string errorMessage))
        {
            await WriteControlErrorAsync(stream, 400, errorCode, errorMessage, cancellationToken).ConfigureAwait(false);
            return;
        }
        await WriteTextAsync(stream, 200,
            JsonSerializer.Serialize(result, HostJsonContext.Default.EffectPackValidationResult),
            JsonContentType, null, cancellationToken).ConfigureAwait(false);
    }
}
