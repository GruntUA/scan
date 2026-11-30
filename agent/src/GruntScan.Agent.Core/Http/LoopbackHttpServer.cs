using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GruntScan.Agent.Http;

/// <summary>
/// A small HTTP/1.1 server on <c>127.0.0.1</c> only — enough for the agent's API and the same on
/// .NET Framework 4.8 and newer .NET (no ASP.NET Core to install, no http.sys URL reservations).
/// </summary>
/// <remarks>
/// Bodies: <c>Content-Length</c> (browsers' <c>fetch</c>) or <c>Transfer-Encoding: chunked</c>
/// (streaming clients), at most <see cref="MaxBodyBytes"/>. Keep-alive and pipelining work; every limit below closes
/// the connection after its error answer.
/// </remarks>
public sealed class LoopbackHttpServer
{
    public const int MaxHeaderBytes = 16 * 1024;
    public const int MaxHeaders = 100;
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxConnections = 64;

    /// <summary>The whole request (line, headers, body) must arrive within it; also the keep-alive idle time.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

    private readonly int _requestedPort;
    private readonly Func<AgentRequest, CancellationToken, Task<AgentResponse>> _handler;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(MaxConnections, MaxConnections);
    private readonly HashSet<Task> _connections = [];
    private TcpListener? _listener;
    private Task? _acceptLoop;

    /// <param name="port">0 — any free port (tests); see <see cref="Port"/> after <see cref="Start"/>.</param>
    public LoopbackHttpServer(int port, Func<AgentRequest, CancellationToken, Task<AgentResponse>> handler, ILogger? logger = null)
    {
        _requestedPort = port;
        Port = port;
        _handler = handler;
        _logger = logger ?? NullLogger.Instance;
    }

    public int Port { get; private set; }

    /// <exception cref="SocketException">The port is taken.</exception>
    public void Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, _requestedPort);
        // Windows: no other process (another user's) may bind the same port next to us.
        if (Compat.IsWindows)
            listener.ExclusiveAddressUse = true;
        listener.Start();
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoop);
    }

    public async Task StopAsync()
    {
        if (_stop.IsCancellationRequested)
            return;
        _stop.Cancel();
        _listener?.Stop();
        if (_acceptLoop is not null)
            await _acceptLoop.ConfigureAwait(false);
        Task[] open;
        lock (_connections)
            open = [.. _connections];
        // Connections close on the stop token; a handler still running (a scan) is not waited for long.
        await Task.WhenAny(Task.WhenAll(open), Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is ObjectDisposedException or SocketException or InvalidOperationException)
            {
                if (_stop.IsCancellationRequested)
                    return;
                _logger.LogWarning(e, "Accept failed");
                continue;
            }
            if (!_slots.Wait(0))
            {
                client.Close();
                continue;
            }
            var task = Task.Run(() => Serve(client));
            lock (_connections)
                _connections.Add(task);
            _ = task.ContinueWith(t =>
            {
                lock (_connections)
                    _connections.Remove(t);
                _slots.Release();
            }, TaskScheduler.Default);
        }
    }

    private async Task Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var reader = new RequestReader(stream);
                while (!_stop.IsCancellationRequested)
                {
                    ReadResult read;
                    // NetworkStream on .NET Framework ignores cancellation tokens: closing the socket is what ends a read.
                    using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                    using (deadline.Token.Register(client.Close))
                    {
                        deadline.CancelAfter(RequestTimeout);
                        read = await reader.Read().ConfigureAwait(false);
                    }
                    if (read.Request is null && read.Error is null)
                        return;
                    if (read.Error is { } error)
                    {
                        await Write(stream, AgentResponse.Text(error.Status, error.Message), keepAlive: false).ConfigureAwait(false);
                        await LingeringClose(client, stream).ConfigureAwait(false);
                        return;
                    }
                    var request = read.Request!;
                    AgentResponse response;
                    try
                    {
                        response = await _handler(request, _stop.Token).ConfigureAwait(false);
                    }
                    catch (Exception e) when (!_stop.IsCancellationRequested)
                    {
                        _logger.LogWarning(e, "{Method} {Path} failed", request.Method, request.Path);
                        response = AgentResponse.Text(StatusCodes.Status500InternalServerError, "Внутрішня помилка агента");
                    }
                    var keepAlive = read.KeepAlive && !_stop.IsCancellationRequested;
                    await Write(stream, response, keepAlive).ConfigureAwait(false);
                    if (!keepAlive)
                        return;
                }
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                // The browser went away, the request timed out, or the server is stopping.
            }
        }
    }

    /// <summary>
    /// After an error answer the client may still be sending (a huge header, a refused body). Closing
    /// with unread bytes makes the OS send a reset, and the client loses the answer — so end our side,
    /// read and drop what is left (bounded), then close (RFC 9112 §9.6).
    /// </summary>
    private static async Task LingeringClose(TcpClient client, Stream stream)
    {
        client.Client.Shutdown(SocketShutdown.Send);
        var buffer = new byte[8192];
        var total = 0;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        using (limit.Token.Register(client.Close))
        {
            while (total < MaxHeaderBytes + MaxBodyBytes)
            {
                var read = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                if (read == 0)
                    return;
                total += read;
            }
        }
    }

    private static async Task Write(Stream stream, AgentResponse response, bool keepAlive)
    {
        var head = new StringBuilder();
        head.Append("HTTP/1.1 ").Append(response.Status.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(StatusCodes.Reason(response.Status)).Append("\r\n");
        foreach (var (name, value) in response.Headers.Select(h => (h.Key, h.Value)))
        {
            if (name.IndexOfAny(['\r', '\n', ':']) >= 0 || value.IndexOfAny(['\r', '\n']) >= 0)
                throw new InvalidOperationException($"Bad response header {name}");
            head.Append(name).Append(": ").Append(value).Append("\r\n");
        }
        // No Content-Length on 204 (RFC 9110 §8.6).
        var body = response.Status == StatusCodes.Status204NoContent ? [] : response.Body;
        if (response.Status != StatusCodes.Status204NoContent)
            head.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        head.Append(keepAlive ? "Connection: keep-alive\r\n" : "Connection: close\r\n");
        head.Append("\r\n");
        var headBytes = Latin1.GetBytes(head.ToString());
        if (body.Length <= 64 * 1024)
        {
            // One write: with NoDelay, head and a small body would otherwise go out as separate packets.
            var bytes = new byte[headBytes.Length + body.Length];
            Buffer.BlockCopy(headBytes, 0, bytes, 0, headBytes.Length);
            Buffer.BlockCopy(body, 0, bytes, headBytes.Length, body.Length);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }
        else
        {
            // A PDF of many pages: not worth copying once more.
            await stream.WriteAsync(headBytes, 0, headBytes.Length).ConfigureAwait(false);
            await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
        }
        await stream.FlushAsync().ConfigureAwait(false);
    }

    private sealed record RequestError(int Status, string Message);

    /// <summary>Request, or Error (answer it and close), or neither — the browser closed the connection.</summary>
    private sealed record ReadResult(AgentRequest? Request, RequestError? Error, bool KeepAlive);

    /// <summary>Reads requests off one connection; bytes past a request stay for the next one.</summary>
    private sealed class RequestReader(Stream stream)
    {
        private byte[] _buffer = new byte[4096];
        private int _start;
        private int _end;

        private static ReadResult Fail(int status, string message) => new(null, new RequestError(status, message), false);

        public async Task<ReadResult> Read()
        {
            // Head: up to the blank line.
            int headEnd;
            while ((headEnd = IndexOfHeadEnd()) < 0)
            {
                if (_end - _start >= MaxHeaderBytes)
                    return Fail(StatusCodes.Status431RequestHeaderFieldsTooLarge, "Завеликі заголовки запиту");
                if (!await Fill().ConfigureAwait(false))
                    return _end == _start
                        ? new ReadResult(null, null, false)
                        : Fail(StatusCodes.Status400BadRequest, "Неповний запит");
            }
            if (headEnd - _start > MaxHeaderBytes)
                return Fail(StatusCodes.Status431RequestHeaderFieldsTooLarge, "Завеликі заголовки запиту");
            var head = Latin1.GetString(_buffer, _start, headEnd - _start);
            _start = headEnd + 4;

            var lines = head.Split(["\r\n"], StringSplitOptions.None);
            var parts = lines[0].Split(' ');
            if (parts.Length != 3 || !IsToken(parts[0]) || !parts[1].StartsWith("/", StringComparison.Ordinal))
                return Fail(StatusCodes.Status400BadRequest, "Неправильний рядок запиту");
            var version = parts[2];
            if (version is not ("HTTP/1.1" or "HTTP/1.0"))
                return Fail(StatusCodes.Status505HttpVersionNotsupported, "Підтримується лише HTTP/1.1");

            if (lines.Length - 1 > MaxHeaders)
                return Fail(StatusCodes.Status431RequestHeaderFieldsTooLarge, "Забагато заголовків");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                var colon = line.IndexOf(':');
                // No whitespace before the colon, no obsolete line folding (RFC 9112 §5).
                if (colon <= 0 || !IsToken(line.Substring(0, colon)))
                    return Fail(StatusCodes.Status400BadRequest, "Неправильний заголовок");
                var name = line.Substring(0, colon);
                var value = line.Substring(colon + 1).Trim(' ', '\t');
                headers[name] = headers.TryGetValue(name, out var earlier) ? $"{earlier}, {value}" : value;
            }

            // .NET Framework's HttpClient (and curl on big bodies) wait for this before sending the body.
            if (headers.TryGetValue("Expect", out var expect)
                && string.Equals(expect, "100-continue", StringComparison.OrdinalIgnoreCase)
                && (headers.ContainsKey("Transfer-Encoding") || (headers.TryGetValue("Content-Length", out var cl) && cl != "0"))
                && _end == _start)
            {
                var proceed = Latin1.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                await stream.WriteAsync(proceed, 0, proceed.Length).ConfigureAwait(false);
            }

            byte[] body;
            if (headers.TryGetValue("Transfer-Encoding", out var encoding))
            {
                // Both headers — a smuggling attempt (RFC 9112 §6.3); only plain "chunked" is spoken.
                if (headers.ContainsKey("Content-Length"))
                    return Fail(StatusCodes.Status400BadRequest, "Transfer-Encoding разом із Content-Length");
                if (!string.Equals(encoding, "chunked", StringComparison.OrdinalIgnoreCase))
                    return Fail(StatusCodes.Status501NotImplemented, "Transfer-Encoding не підтримується");
                var (chunked, error) = await ReadChunked().ConfigureAwait(false);
                if (error is not null)
                    return new ReadResult(null, error, false);
                body = chunked!;
            }
            else
            {
                var length = 0;
                if (headers.TryGetValue("Content-Length", out var rawLength)
                    && !int.TryParse(rawLength, NumberStyles.None, CultureInfo.InvariantCulture, out length))
                    return Fail(StatusCodes.Status400BadRequest, "Неправильний Content-Length");
                if (length > MaxBodyBytes)
                    return Fail(StatusCodes.Status413PayloadTooLarge, "Завелике тіло запиту");
                if (!await Ensure(length).ConfigureAwait(false))
                    return Fail(StatusCodes.Status400BadRequest, "Неповне тіло запиту");
                body = Take(length);
            }

            var connection = headers.TryGetValue("Connection", out var c) ? c : "";
            var keepAlive = version == "HTTP/1.1"
                ? connection.IndexOf("close", StringComparison.OrdinalIgnoreCase) < 0
                : connection.IndexOf("keep-alive", StringComparison.OrdinalIgnoreCase) >= 0;

            var target = parts[1];
            var q = target.IndexOf('?');
            var path = q < 0 ? target : target.Substring(0, q);
            var query = q < 0 ? new Dictionary<string, string>() : ParseQuery(target.Substring(q + 1));
            return new ReadResult(new AgentRequest(parts[0], path, query, headers, body), null, keepAlive);
        }

        /// <summary><c>size[;ext]CRLF data CRLF</c> … <c>0CRLF [trailers] CRLF</c>; trailers are dropped.</summary>
        private async Task<(byte[]? Body, RequestError? Error)> ReadChunked()
        {
            var body = new MemoryStream();
            while (true)
            {
                var line = await ReadLine().ConfigureAwait(false);
                if (line is null)
                    return (null, new RequestError(StatusCodes.Status400BadRequest, "Неправильне chunked-тіло"));
                var semicolon = line.IndexOf(';');
                var hex = (semicolon < 0 ? line : line.Substring(0, semicolon)).Trim();
                if (hex.Length is 0 or > 8
                    || !int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var size)
                    || size < 0)
                    return (null, new RequestError(StatusCodes.Status400BadRequest, "Неправильний розмір chunk"));
                if (size == 0)
                    break;
                if (body.Length + size > MaxBodyBytes)
                    return (null, new RequestError(StatusCodes.Status413PayloadTooLarge, "Завелике тіло запиту"));
                if (!await Ensure(size + 2).ConfigureAwait(false) || _buffer[_start + size] != '\r' || _buffer[_start + size + 1] != '\n')
                    return (null, new RequestError(StatusCodes.Status400BadRequest, "Неправильне chunked-тіло"));
                body.Write(_buffer, _start, size);
                _start += size + 2;
            }
            // Trailer section up to the empty line.
            for (var i = 0; ; i++)
            {
                var trailer = await ReadLine().ConfigureAwait(false);
                if (trailer is null || i >= MaxHeaders)
                    return (null, new RequestError(StatusCodes.Status400BadRequest, "Неправильне chunked-тіло"));
                if (trailer.Length == 0)
                    return (body.ToArray(), null);
            }
        }

        /// <summary>One CRLF-ended line (at most 1 KB); <c>null</c> when it is longer or the stream ends.</summary>
        private async Task<string?> ReadLine()
        {
            while (true)
            {
                for (var i = _start; i + 1 < _end; i++)
                {
                    if (_buffer[i] == '\r' && _buffer[i + 1] == '\n')
                    {
                        var line = Latin1.GetString(_buffer, _start, i - _start);
                        _start = i + 2;
                        return line;
                    }
                }
                if (_end - _start > 1024 || !await Fill().ConfigureAwait(false))
                    return null;
            }
        }

        /// <summary>Waits until <paramref name="count"/> bytes are buffered; <c>false</c> if the stream ends first.</summary>
        private async Task<bool> Ensure(int count)
        {
            while (_end - _start < count)
            {
                if (!await Fill().ConfigureAwait(false))
                    return false;
            }
            return true;
        }

        private byte[] Take(int count)
        {
            var bytes = new byte[count];
            Buffer.BlockCopy(_buffer, _start, bytes, 0, count);
            _start += count;
            return bytes;
        }

        private int IndexOfHeadEnd()
        {
            for (var i = _start; i + 3 < _end; i++)
            {
                if (_buffer[i] == '\r' && _buffer[i + 1] == '\n' && _buffer[i + 2] == '\r' && _buffer[i + 3] == '\n')
                    return i;
            }
            return -1;
        }

        /// <summary>Reads more bytes; <c>false</c> at the end of the stream.</summary>
        private async Task<bool> Fill()
        {
            if (_start > 0)
            {
                Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                _end -= _start;
                _start = 0;
            }
            if (_end == _buffer.Length)
                Array.Resize(ref _buffer, Math.Min(_buffer.Length * 2, MaxHeaderBytes + MaxBodyBytes + 4));
            var read = await stream.ReadAsync(_buffer, _end, _buffer.Length - _end).ConfigureAwait(false);
            if (read == 0)
                return false;
            _end += read;
            return true;
        }

        private static bool IsToken(string s)
        {
            if (s.Length == 0)
                return false;
            foreach (var ch in s)
            {
                if (ch <= ' ' || ch >= 127 || "()<>@,;:\\\"/[]?={}".IndexOf(ch) >= 0)
                    return false;
            }
            return true;
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in query.Split('&'))
            {
                if (pair.Length == 0)
                    continue;
                var eq = pair.IndexOf('=');
                var key = Decode(eq < 0 ? pair : pair.Substring(0, eq));
                var value = eq < 0 ? "" : Decode(pair.Substring(eq + 1));
                if (!result.ContainsKey(key))
                    result[key] = value;
            }
            return result;
        }

        private static string Decode(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));
    }
}
