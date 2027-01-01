using System.Net.Sockets;
using System.Text.Json;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbServer
{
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
            case CalibrationOperationStatus.InvalidInput:
                await WriteControlErrorAsync(stream, 400, "calibration_invalid_input", error ?? "校准输入无效", cancellationToken).ConfigureAwait(false);
                break;
            case CalibrationOperationStatus.WriteFailed:
                await WriteControlErrorAsync(stream, 409, "calibration_write_failed", error ?? "写入校准帧失败", cancellationToken).ConfigureAwait(false);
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
        if (!_runtime.TryExportCalibrationDetailed(request?.Note, request?.DeviceKey, request?.IncludeDiagnostics == true, out var result, out string? error) || result == null)
        {
            if (!string.IsNullOrEmpty(request?.DeviceKey) && !_runtime.IsKnownDeviceKey(request.DeviceKey))
                await WriteControlErrorAsync(stream, 404, "device_not_found", error ?? "未找到指定设备", cancellationToken).ConfigureAwait(false);
            else
                await WriteControlErrorAsync(stream, 409, "calibration_unavailable", error ?? "无法导出校准结果", cancellationToken).ConfigureAwait(false);
            return;
        }
        var resp = new CalibrationExportResponse(result.FileName, result.Markdown, result.Diff, result.LayoutPatchJson, result.CalibrationJson);
        await WriteTextAsync(stream, 200, JsonSerializer.Serialize(resp, HostJsonContext.Default.CalibrationExportResponse), JsonContentType, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandlePostCalibrationImportAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        var (body, errorStatus) = await TryReadBodyAsync(stream, req, MaxStateBodyBytes, cancellationToken).ConfigureAwait(false);
        if (errorStatus != 0) { await WriteStatusAsync(stream, errorStatus, cancellationToken).ConfigureAwait(false); return; }
        if (body == null || body.Length == 0) { await WriteControlErrorAsync(stream, 400, "invalid_json", "缺少请求体", cancellationToken).ConfigureAwait(false); return; }
        CalibrationImportRequest? request;
        try { request = JsonSerializer.Deserialize(body, HostJsonContext.Default.CalibrationImportRequest); }
        catch (JsonException) { await WriteControlErrorAsync(stream, 400, "invalid_json", "请求体 JSON 无效", cancellationToken).ConfigureAwait(false); return; }
        if (request == null || string.IsNullOrWhiteSpace(request.CalibrationJson))
        {
            await WriteControlErrorAsync(stream, 400, "calibration_import_invalid", "缺少 calibrationJson 字段", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (!_runtime.TryImportCalibration(request.DeviceKey, request.CalibrationJson, out var outcome, out var status, out string? error) || outcome == null)
        {
            if (status == CalibrationOperationStatus.InvalidInput)
                await WriteControlErrorAsync(stream, 400, "calibration_import_invalid", error ?? "校准 JSON 校验失败", cancellationToken).ConfigureAwait(false);
            else
                await WriteOperationErrorAsync(stream, status, error, 409, "calibration_unavailable", "导入校准失败", cancellationToken).ConfigureAwait(false);
            return;
        }
        var ev = ToCalibrationEventPayload(outcome.Snapshot, _runtime.CalibrationDeviceKey ?? request.DeviceKey);
        var resp = new CalibrationImportResponse(outcome.ImportedCount, outcome.TotalCount, ev);
        await WriteTextAsync(stream, 200, JsonSerializer.Serialize(resp, HostJsonContext.Default.CalibrationImportResponse), JsonContentType, null, cancellationToken).ConfigureAwait(false);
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
}
