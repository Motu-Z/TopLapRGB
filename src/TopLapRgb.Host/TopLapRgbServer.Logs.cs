using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;

namespace TopLapRgb.Host;

public sealed partial class TopLapRgbServer
{
    private async Task HandlePostOpenLogsAsync(NetworkStream stream, HttpRequestData req, CancellationToken cancellationToken)
    {
        if (!Authorized(req)) { await WriteStatusAsync(stream, 403, cancellationToken).ConfigureAwait(false); return; }
        string? directory = _options.LogDirectory;
        if (string.IsNullOrWhiteSpace(directory))
        {
            await WriteControlErrorAsync(stream, 500, "log_dir_unavailable", "未配置日志目录", cancellationToken).ConfigureAwait(false);
            return;
        }
        try
        {
            directory = Path.GetFullPath(directory);
            Directory.CreateDirectory(directory);
            bool opened = _options.OpenDirectory != null ? _options.OpenDirectory(directory) : OpenDirectoryWithExplorer(directory);
            if (!opened)
            {
                await WriteControlErrorAsync(stream, 500, "open_log_dir_failed", "无法打开日志目录", cancellationToken).ConfigureAwait(false);
                return;
            }
            string body = JsonSerializer.Serialize(new LogDirectoryPayload(true, directory), HostJsonContext.Default.LogDirectoryPayload);
            await WriteTextAsync(stream, 200, body, JsonContentType, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Win32Exception or InvalidOperationException)
        {
            Report("打开日志目录失败：" + ex.GetType().Name + " " + ex.Message, LogSeverity.Warn);
            await WriteControlErrorAsync(stream, 500, "open_log_dir_failed", "无法打开日志目录：" + ex.Message, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool OpenDirectoryWithExplorer(string directory)
    {
        var info = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        info.ArgumentList.Add(directory);
        using var process = Process.Start(info);
        return process != null;
    }
}
