// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using AetherNetNodeService.Host.Cast;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// The HTTP that other devices on the network fetch from AetherNetService — a cast renderer's descriptions and
/// commands, the media a TV plays — answered on a socket of the service's own (<see cref="PlainHttpServer"/>). Windows
/// refused the renderer's HttpListener port 8098 to this PC's AetherNetService, installed without administrator rights
/// ("Access is denied", 2026-12-02).
/// </summary>
public sealed class PlainHttpServerTests : IDisposable
{
    private readonly HttpClient _client = new();
    private readonly List<PlainHttpServer> _servers = [];
    private readonly List<PlainHttpServer.Request> _asked = [];

    public void Dispose()
    {
        _client.Dispose();
        foreach (var server in _servers) server.Dispose();
    }

    private string Serve(Func<PlainHttpServer.Request, PlainHttpServer.Response> answer)
    {
        var server = new PlainHttpServer(request =>
        {
            lock (_asked) _asked.Add(request);
            return answer(request);
        });
        server.Start(0);
        _servers.Add(server);
        return $"http://127.0.0.1:{server.Port}";
    }

    private static PlainHttpServer.Response Text(string text) => new(200, "text/plain", Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task A_GET_is_answered()
    {
        var at = Serve(_ => Text("hello"));

        using var response = await _client.GetAsync($"{at}/desc.xml");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("hello", await response.Content.ReadAsStringAsync());
        Assert.Equal("/desc.xml", Assert.Single(_asked).Path);
    }

    [Fact]
    public async Task A_POST_brings_its_body_and_its_headers_in_any_case()
    {
        var at = Serve(_ => Text("done"));
        using var post = new HttpRequestMessage(HttpMethod.Post, $"{at}/avt/control")
        {
            Content = new StringContent("<Play/>", Encoding.UTF8, "text/xml"),
        };
        post.Headers.TryAddWithoutValidation("SOAPACTION", "\"urn:schemas-upnp-org:service:AVTransport:1#Play\"");

        using var response = await _client.SendAsync(post);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var asked = Assert.Single(_asked);
        Assert.Equal("POST", asked.Method);
        Assert.Equal("/avt/control", asked.Path);
        Assert.Equal("\"urn:schemas-upnp-org:service:AVTransport:1#Play\"", asked.Headers["soapaction"]);
        Assert.Equal("<Play/>", Encoding.UTF8.GetString(asked.Body));
    }

    [Fact]
    public async Task A_query_is_not_part_of_the_path()
    {
        var at = Serve(_ => Text("x"));

        using var response = await _client.GetAsync($"{at}/cast/abc?t=1");

        Assert.Equal("/cast/abc", Assert.Single(_asked).Path);
    }

    [Fact]
    public async Task A_body_sent_in_chunks_arrives_whole()
    {
        var at = Serve(_ => Text("done"));
        using var post = new HttpRequestMessage(HttpMethod.Post, $"{at}/avt/control")
        {
            Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(new string('a', 5000) + "end"))),
        };
        post.Headers.TransferEncodingChunked = true;

        using var response = await _client.SendAsync(post);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new string('a', 5000) + "end", Encoding.UTF8.GetString(Assert.Single(_asked).Body));
    }

    [Fact]
    public async Task A_caller_waiting_to_be_told_to_go_on_is_told()
    {
        var at = Serve(_ => Text("done"));
        using var post = new HttpRequestMessage(HttpMethod.Post, $"{at}/avt/control")
        {
            Content = new StringContent(new string('b', 3000)),
        };
        post.Headers.ExpectContinue = true;

        using var response = await _client.SendAsync(post);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3000, Assert.Single(_asked).Body.Length);
    }

    [Fact]
    public async Task A_HEAD_gets_the_length_but_not_the_body()
    {
        var at = Serve(_ => Text("hello"));

        using var response = await _client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"{at}/cast/abc"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5, response.Content.Headers.ContentLength);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task An_answer_that_throws_is_a_500()
    {
        var at = Serve(_ => throw new InvalidOperationException("broken"));

        using var response = await _client.GetAsync($"{at}/desc.xml");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task A_body_larger_than_a_command_is_refused_unread()
    {
        var at = Serve(_ => Text("never"));

        var reply = await RawAsync(at, $"POST /avt/control HTTP/1.1\r\nHost: x\r\nContent-Length: {PlainHttpServer.MaxBody + 1}\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 413", reply);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_head_that_never_ends_is_refused()
    {
        var at = Serve(_ => Text("never"));

        // Exactly as much as a head may be, and still no blank line: nothing is left unread to reset the connection.
        const string Start = "GET / HTTP/1.1\r\nX: ";
        var reply = await RawAsync(at, Start + new string('h', PlainHttpServer.MaxHead - Start.Length));

        Assert.StartsWith("HTTP/1.1 431", reply);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task What_is_not_HTTP_is_refused()
    {
        var at = Serve(_ => Text("never"));

        var reply = await RawAsync(at, "HELLO\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 400", reply);
        Assert.Empty(_asked);
    }

    [Fact]
    public void A_port_already_taken_says_so()
    {
        var at = new Uri(Serve(_ => Text("x")));
        using var second = new PlainHttpServer(_ => Text("y"));

        Assert.ThrowsAny<SocketException>(() => second.Start(at.Port));
    }

    /// <summary>The renderer's own answers, over the socket: what a caster reads first, and a command it sends.</summary>
    [Fact]
    public async Task The_renderer_answers_a_caster_over_its_socket()
    {
        using var renderer = new UpnpRendererService();
        string? played = null;
        renderer.PlayRequested += (uri, _) => played = uri;
        var server = new PlainHttpServer(renderer.Serve);
        _servers.Add(server);
        server.Start(0);
        var at = $"http://127.0.0.1:{server.Port}";

        using var description = await _client.GetAsync($"{at}/desc.xml");
        using var post = new HttpRequestMessage(HttpMethod.Post, $"{at}/avt/control") { Content = new StringContent("<s:Envelope/>") };
        post.Headers.TryAddWithoutValidation("SOAPACTION", "\"urn:schemas-upnp-org:service:AVTransport:1#Play\"");
        using var play = await _client.SendAsync(post);
        using var missing = await _client.GetAsync($"{at}/nothing.xml");

        Assert.Equal(HttpStatusCode.OK, description.StatusCode);
        Assert.Contains("urn:schemas-upnp-org:device:MediaRenderer:1", await description.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, play.StatusCode);
        Assert.Contains("PlayResponse", await play.Content.ReadAsStringAsync());
        Assert.NotNull(played);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    /// <summary>A TV opens with a Range request, and only plays once that range comes back as one.</summary>
    [Fact]
    public async Task A_TV_gets_the_range_it_asked_for()
    {
        using var cast = new DlnaCastService();
        cast.Offer("abc123", "video/mp4", [0, 1, 2, 3, 4, 5, 6, 7, 8, 9]);
        var server = new PlainHttpServer(cast.ServeMedia);
        _servers.Add(server);
        server.Start(0);
        var at = $"http://127.0.0.1:{server.Port}";

        using var whole = await _client.GetAsync($"{at}/cast/abc123");
        using var ask = new HttpRequestMessage(HttpMethod.Get, $"{at}/cast/abc123");
        ask.Headers.Range = new RangeHeaderValue(2, 5);
        using var part = await _client.SendAsync(ask);
        using var other = await _client.GetAsync($"{at}/cast/somethingelse");

        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(10, (await whole.Content.ReadAsByteArrayAsync()).Length);
        Assert.Equal("bytes", Assert.Single(whole.Headers.AcceptRanges));
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(new byte[] { 2, 3, 4, 5 }, await part.Content.ReadAsByteArrayAsync());
        Assert.Equal("bytes 2-5/10", part.Content.Headers.ContentRange?.ToString());
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    /// <summary>Bytes as they are on the wire, and the first line of what comes back.</summary>
    private static async Task<string> RawAsync(string at, string sent)
    {
        var uri = new Uri(at);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(uri.Host, uri.Port);
        var stream = tcp.GetStream();
        try { await stream.WriteAsync(Encoding.ASCII.GetBytes(sent)); } catch (IOException) { /* refused mid-write */ }

        var buffer = new byte[512];
        var got = 0;
        using var within = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (got < buffer.Length)
        {
            int n;
            try { n = await stream.ReadAsync(buffer.AsMemory(got), within.Token); }
            catch (IOException) { break; }
            if (n <= 0) break;
            got += n;
            if (Array.IndexOf(buffer, (byte)'\n', 0, got) >= 0) break;
        }

        return Encoding.ASCII.GetString(buffer, 0, got);
    }
}
