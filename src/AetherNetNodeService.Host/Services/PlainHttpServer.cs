// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AetherNetNodeService.Host;

/// <summary>
/// A small HTTP/1.1 server on a socket of this process's own, for what other devices on the network fetch from it: a
/// cast renderer's descriptions and control, the media a TV plays.
/// </summary>
/// <remarks>
/// <para>
/// Not <see cref="HttpListener"/>. On Windows that is the system's HTTP.sys, and a program installed for one person,
/// without administrator rights, may not take an address on the network there unless an administrator reserved it
/// first: this PC's renderer was refused port 8098 ("Access is denied", 2026-12-02). Nor does the firewall ever ask the
/// person about it, because the listener is then the System process rather than the app. A socket of the app's own
/// needs neither.
/// </para>
/// <para>
/// One request per connection, answered and closed. What it reads is bounded — the head, the body, and how long it
/// waits for them — since anything on the network can connect.
/// </para>
/// </remarks>
public sealed class PlainHttpServer : IDisposable
{
    /// <summary>What was asked: the method, the path without its query, the headers (any case), and the body.</summary>
    public sealed record Request(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Body);

    /// <summary>The answer: a status, the body and its type, and any other headers. A HEAD gets all but the body.</summary>
    public sealed record Response(
        int Status,
        string? ContentType = null,
        ReadOnlyMemory<byte> Body = default,
        IReadOnlyDictionary<string, string>? Headers = null)
    {
        public static Response NotFound { get; } = new(404);
    }

    /// <summary>The most a request's line and headers may be.</summary>
    public const int MaxHead = 16 * 1024;

    /// <summary>The most a request's body may be: a renderer's commands are a few kilobytes.</summary>
    public const int MaxBody = 1024 * 1024;

    /// <summary>How long a request may take to arrive, from the connection on.</summary>
    public static readonly TimeSpan ReadWithin = TimeSpan.FromSeconds(10);

    private readonly Func<Request, Response> _answer;
    private TcpListener? _listener;
    private CancellationTokenSource? _stop;

    /// <param name="answer">The answer to each request. One that throws is answered 500.</param>
    public PlainHttpServer(Func<Request, Response> answer) =>
        _answer = answer ?? throw new ArgumentNullException(nameof(answer));

    /// <summary>The port it listens on, once started.</summary>
    public int Port { get; private set; }

    /// <summary>Listen on every address of this device at <paramref name="port"/>; 0 lets the system pick one.</summary>
    /// <exception cref="SocketException">The port is taken, or the system refused it.</exception>
    public void Start(int port)
    {
        if (_listener is not null) throw new InvalidOperationException("already listening");

        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _stop = new CancellationTokenSource();
        _ = AcceptAsync(listener, _stop.Token);
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stop).ConfigureAwait(false); }
            catch (Exception) { return; }   // stopped
            _ = Task.Run(() => ServeAsync(client, stop), CancellationToken.None);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken stop)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();

                Request? request;
                int refuse;
                using (var reading = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    reading.CancelAfter(ReadWithin);
                    (request, refuse) = await ReadAsync(stream, reading.Token).ConfigureAwait(false);
                }

                if (request is null)
                {
                    if (refuse != 0) await WriteAsync(stream, "GET", new Response(refuse), stop).ConfigureAwait(false);
                    return;
                }

                Response response;
                try { response = _answer(request); }
                catch (Exception) { response = new Response(500); }

                // Not held to the reading deadline: a TV takes a video at its own pace.
                await WriteAsync(stream, request.Method, response, stop).ConfigureAwait(false);
            }
            catch (Exception) { /* the other end went away, or took too long */ }
        }
    }

    /// <summary>A request, or why there is none: a status to refuse it with, or 0 when there is nobody to answer.</summary>
    private static async Task<(Request? Request, int Refuse)> ReadAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxHead];
        var got = 0;
        int headEnd;
        while ((headEnd = HeadEnd(buffer, got)) < 0)
        {
            if (got == buffer.Length) return (null, 431);
            var n = await stream.ReadAsync(buffer.AsMemory(got), ct).ConfigureAwait(false);
            if (n <= 0) return (null, 0);
            got += n;
        }

        var lines = Encoding.ASCII.GetString(buffer, 0, headEnd).Split("\r\n");
        var first = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return (null, 400);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            if (line.Length == 0) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) return (null, 400);
            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            headers[name] = headers.TryGetValue(name, out var before) ? before + ", " + value : value;
        }

        var incoming = new Incoming(stream, buffer, headEnd, got - headEnd);
        var expects = headers.TryGetValue("Expect", out var expect) && expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase);

        byte[] body;
        if (headers.TryGetValue("Transfer-Encoding", out var encoding) && encoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            if (expects && !incoming.Buffered) await ContinueAsync(stream, ct).ConfigureAwait(false);
            var (chunked, status) = await ReadChunkedAsync(incoming, ct).ConfigureAwait(false);
            if (chunked is null) return (null, status);
            body = chunked;
        }
        else if (headers.TryGetValue("Content-Length", out var given))
        {
            if (!int.TryParse(given, NumberStyles.None, CultureInfo.InvariantCulture, out var length)) return (null, 400);
            if (length > MaxBody) return (null, 413);
            if (expects && length > 0 && !incoming.Buffered) await ContinueAsync(stream, ct).ConfigureAwait(false);
            body = new byte[length];
            if (!await incoming.ReadExactlyAsync(body, ct).ConfigureAwait(false)) return (null, 0);
        }
        else
        {
            body = [];
        }

        return (new Request(first[0], PathOf(first[1]), headers, body), 0);
    }

    /// <summary>A chunked body, whole; or null and the status to refuse it with.</summary>
    private static async Task<(byte[]? Body, int Refuse)> ReadChunkedAsync(Incoming incoming, CancellationToken ct)
    {
        using var body = new MemoryStream();
        while (true)
        {
            var line = await incoming.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) return (null, 400);

            var size = line.Split(';')[0].Trim();
            if (!int.TryParse(size, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var length) || length < 0)
                return (null, 400);

            if (length == 0)
            {
                // The trailer: header lines, then an empty one.
                while (await incoming.ReadLineAsync(ct).ConfigureAwait(false) is { Length: > 0 }) { }
                return (body.ToArray(), 0);
            }

            if (body.Length + length > MaxBody) return (null, 413);
            var chunk = new byte[length];
            if (!await incoming.ReadExactlyAsync(chunk, ct).ConfigureAwait(false)) return (null, 0);
            body.Write(chunk);
            if (await incoming.ReadLineAsync(ct).ConfigureAwait(false) is not { Length: 0 }) return (null, 400);
        }
    }

    private static Task ContinueAsync(NetworkStream stream, CancellationToken ct) =>
        stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), ct).AsTask();

    private static async Task WriteAsync(NetworkStream stream, string method, Response response, CancellationToken ct)
    {
        var head = new StringBuilder()
            .Append("HTTP/1.1 ").Append(response.Status.ToString(CultureInfo.InvariantCulture)).Append(' ')
            .Append(Reason(response.Status)).Append("\r\n");
        if (response.ContentType is { } type) head.Append("Content-Type: ").Append(type).Append("\r\n");
        if (response.Headers is { } more)
            foreach (var (name, value) in more)
                head.Append(name).Append(": ").Append(value).Append("\r\n");
        head.Append("Content-Length: ").Append(response.Body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n")
            .Append("Connection: close\r\n\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), ct).ConfigureAwait(false);
        if (method != "HEAD" && !response.Body.IsEmpty) await stream.WriteAsync(response.Body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        206 => "Partial Content",
        400 => "Bad Request",
        404 => "Not Found",
        413 => "Content Too Large",
        431 => "Request Header Fields Too Large",
        500 => "Internal Server Error",
        _ => "",
    };

    /// <summary>Where the head ends: the first byte after its blank line; -1 while it has not.</summary>
    private static int HeadEnd(byte[] buffer, int got)
    {
        for (var i = 3; i < got; i++)
            if (buffer[i] == '\n' && buffer[i - 1] == '\r' && buffer[i - 2] == '\n' && buffer[i - 3] == '\r')
                return i + 1;
        return -1;
    }

    /// <summary>The path a request names, without its query, whether it was sent as a path or a whole address.</summary>
    private static string PathOf(string target)
    {
        if (target.Contains("://", StringComparison.Ordinal))
            target = Uri.TryCreate(target, UriKind.Absolute, out var uri) ? uri.AbsolutePath : "/";
        var end = target.IndexOfAny(['?', '#']);
        return end >= 0 ? target[..end] : target;
    }

    /// <summary>What came after the head: the bytes already read with it first, then the connection.</summary>
    private sealed class Incoming(NetworkStream stream, byte[] early, int start, int count)
    {
        private int _start = start;
        private int _count = count;

        /// <summary>Whether some of the body came with the head, so the other end did not wait to be told to go on.</summary>
        public bool Buffered => _count > 0;

        private async ValueTask<int> ReadAsync(Memory<byte> into, CancellationToken ct)
        {
            if (_count > 0)
            {
                var n = Math.Min(_count, into.Length);
                early.AsMemory(_start, n).CopyTo(into);
                _start += n;
                _count -= n;
                return n;
            }

            return await stream.ReadAsync(into, ct).ConfigureAwait(false);
        }

        public async ValueTask<bool> ReadExactlyAsync(Memory<byte> into, CancellationToken ct)
        {
            var have = 0;
            while (have < into.Length)
            {
                var n = await ReadAsync(into[have..], ct).ConfigureAwait(false);
                if (n <= 0) return false;
                have += n;
            }

            return true;
        }

        /// <summary>One line, without its CRLF; null when the connection ends first or the line runs too long.</summary>
        public async ValueTask<string?> ReadLineAsync(CancellationToken ct)
        {
            var line = new StringBuilder();
            var one = new byte[1];
            while (line.Length <= 256)
            {
                if (await ReadAsync(one, ct).ConfigureAwait(false) <= 0) return null;
                if (one[0] == '\n') return line.ToString().TrimEnd('\r');
                line.Append((char)one[0]);
            }

            return null;
        }
    }

    public void Dispose()
    {
        try { _stop?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _stop?.Dispose();
        _stop = null;
        _listener = null;
    }
}
