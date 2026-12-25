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

    private void Report(string message) => Report(message, LogSeverity.Info);

    private void Report(string message, LogSeverity severity)
    {
        if (_runtime != null && !_runtime.AllowsLog(severity)) return;
        _log?.Invoke(message.StartsWith("[toplaprgb]", StringComparison.Ordinal) ? message : "[toplaprgb] " + message);
    }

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
        private FrameBuffer[] _frames;
        private readonly Queue<byte[]> _events = new();
        private readonly object _bufLock = new();
        private readonly SemaphoreSlim _signal = new(0, 1);
        private int _closed;

        private sealed class FrameBuffer(int ledCount)
        {
            public byte[] Front { get; set; } = Header(ledCount);
            public byte[] Back { get; set; } = Header(ledCount);
            public bool Dirty;

            private static byte[] Header(int ledCount)
            {
                var buffer = new byte[3 + ledCount * 3];
                buffer[0] = 0x01;
                return buffer;
            }
        }

        public WsClient(WebSocket socket, int[] ledCounts, int epoch)
        {
            _socket = socket;
            _frames = BuildFrames(ledCounts, epoch);
        }

        private static FrameBuffer[] BuildFrames(int[] ledCounts, int epoch)
        {
            var frames = new FrameBuffer[ledCounts.Length];
            for (int i = 0; i < frames.Length; i++)
            {
                frames[i] = new FrameBuffer(ledCounts[i]);
                frames[i].Front[1] = (byte)i;
                frames[i].Front[2] = (byte)epoch;
                frames[i].Back[1] = (byte)i;
                frames[i].Back[2] = (byte)epoch;
            }
            return frames;
        }

        public void UpdateTopology(int[] ledCounts, int epoch)
        {
            lock (_bufLock) _frames = BuildFrames(ledCounts, epoch);
        }

        public void CopyFrame(int devIdx, int epoch, ReadOnlySpan<RgbColor> pixels)
        {
            lock (_bufLock)
            {
                if ((uint)devIdx >= (uint)_frames.Length) return;
                var fb = _frames[devIdx];
                if (fb.Back.Length != 3 + pixels.Length * 3) return;
                fb.Back[0] = 0x01;
                fb.Back[1] = (byte)devIdx;
                fb.Back[2] = (byte)epoch;
                int o = 3;
                foreach (var c in pixels)
                {
                    fb.Back[o++] = c.R;
                    fb.Back[o++] = c.G;
                    fb.Back[o++] = c.B;
                }
                fb.Dirty = true;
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
                    List<byte[]>? frames = null;
                    lock (_bufLock)
                    {
                        if (_events.Count > 0)
                        {
                            events = _events.ToArray();
                            _events.Clear();
                        }
                        else events = [];
                        for (int i = 0; i < _frames.Length; i++)
                        {
                            var fb = _frames[i];
                            if (!fb.Dirty) continue;
                            (fb.Front, fb.Back) = (fb.Back, fb.Front);
                            (frames ??= new List<byte[]>()).Add(fb.Front);
                            fb.Dirty = false;
                        }
                    }
                    foreach (var payload in events)
                        await SendAsync(payload, token).ConfigureAwait(false);
                    if (frames != null)
                    {
                        foreach (var frame in frames)
                            await SendAsync(frame, token).ConfigureAwait(false);
                    }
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
