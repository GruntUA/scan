using System.Net;
using System.Net.Sockets;
using System.Text;
using GruntScan.Agent.Config;
using GruntScan.Agent.Http;

namespace GruntScan.Agent.Tests;

/// <summary>The agent's own HTTP/1.1 server, byte by byte (browsers are not the only clients).</summary>
public sealed class HttpServerTests : IAsyncLifetime
{
    private LoopbackHttpServer _server = null!;

    public Task InitializeAsync()
    {
        _server = new LoopbackHttpServer(0, (request, _) =>
        {
            var echo = $"{request.Method} {request.Path} q={request.QueryValue("q")} body={Encoding.UTF8.GetString(request.Body)}";
            return Task.FromResult(request.Path == "/empty"
                ? AgentResponse.Empty(StatusCodes.Status204NoContent)
                : AgentResponse.Text(StatusCodes.Status200OK, echo));
        });
        _server.Start();
        return Task.CompletedTask;
    }

    public Task DisposeAsync() => _server.StopAsync();

    private async Task<string> Raw(string request, int expectedResponses = 1)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _server.Port);
        var stream = client.GetStream();
        var bytes = Encoding.UTF8.GetBytes(request);
        await stream.WriteAsync(bytes, 0, bytes.Length);
        var text = new StringBuilder();
        var buffer = new byte[65536];
        while (true)
        {
            var reading = stream.ReadAsync(buffer, 0, buffer.Length);
            if (await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(5))) != reading)
                throw new TimeoutException($"No answer; got so far: {text}");
            var read = await reading;
            if (read == 0)
                break;
            text.Append(Encoding.UTF8.GetString(buffer, 0, read));
            var all = text.ToString();
            // Keep-alive: stop once the expected responses are complete; "close" — read to the end.
            if (CountResponses(all) >= expectedResponses && !all.Contains("Connection: close"))
                break;
        }
        return text.ToString();
    }

    /// <summary>Complete responses in <paramref name="text"/>: head plus Content-Length bytes of body.</summary>
    private static int CountResponses(string text)
    {
        var count = 0;
        var at = 0;
        while (true)
        {
            var headEnd = text.IndexOf("\r\n\r\n", at, StringComparison.Ordinal);
            if (headEnd < 0)
                return count;
            var head = text.Substring(at, headEnd - at);
            var length = 0;
            foreach (var line in head.Split(["\r\n"], StringSplitOptions.None))
            {
                if (line.StartsWith("Content-Length: ", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line.Substring("Content-Length: ".Length), System.Globalization.CultureInfo.InvariantCulture);
            }
            var end = headEnd + 4 + length; // ASCII bodies in these tests: chars = bytes
            if (end > text.Length)
                return count;
            count++;
            at = end;
        }
    }

    [Fact]
    public async Task Parses_path_query_and_body()
    {
        var response = await Raw("POST /x/y?q=a%20b+c HTTP/1.1\r\nHost: h\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhello");
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", response);
        Assert.Contains("Connection: close", response);
        Assert.EndsWith("POST /x/y q=a b c body=hello", response);
    }

    [Fact]
    public async Task Reads_chunked_bodies()
    {
        var response = await Raw(
            "POST /c HTTP/1.1\r\nHost: h\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n" +
            "3;ext=1\r\nhel\r\n2\r\nlo\r\n0\r\nX-Trailer: y\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", response);
        Assert.EndsWith("body=hello", response);
    }

    [Fact]
    public async Task Answers_expect_100_continue_before_the_body()
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _server.Port);
        var stream = client.GetStream();
        var head = Encoding.ASCII.GetBytes(
            "POST /e HTTP/1.1\r\nHost: h\r\nContent-Length: 2\r\nExpect: 100-continue\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head, 0, head.Length);
        var buffer = new byte[1024];
        var reading = stream.ReadAsync(buffer, 0, buffer.Length);
        Assert.Same(reading, await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(5))));
        Assert.StartsWith("HTTP/1.1 100 Continue\r\n\r\n", Encoding.ASCII.GetString(buffer, 0, await reading));

        var rest = await SendAndReadToEnd(stream, "ok");
        Assert.StartsWith("HTTP/1.1 200 OK\r\n", rest);
        Assert.EndsWith("body=ok", rest);
    }

    private static async Task<string> SendAndReadToEnd(NetworkStream stream, string send)
    {
        var bytes = Encoding.ASCII.GetBytes(send);
        await stream.WriteAsync(bytes, 0, bytes.Length);
        var text = new StringBuilder();
        var buffer = new byte[4096];
        while (true)
        {
            var reading = stream.ReadAsync(buffer, 0, buffer.Length);
            if (await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(5))) != reading)
                throw new TimeoutException($"No answer; got so far: {text}");
            var read = await reading;
            if (read == 0)
                return text.ToString();
            text.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }
    }

    [Fact]
    public async Task Keeps_the_connection_for_pipelined_requests()
    {
        var response = await Raw(
            "GET /one HTTP/1.1\r\nHost: h\r\n\r\nGET /two HTTP/1.1\r\nHost: h\r\n\r\n", expectedResponses: 2);
        Assert.Equal(2, CountResponses(response));
        Assert.Contains("GET /one", response);
        Assert.Contains("GET /two", response);
        Assert.Contains("Connection: keep-alive", response);
    }

    [Fact]
    public async Task No_content_length_on_204()
    {
        var response = await Raw("GET /empty HTTP/1.1\r\nHost: h\r\nConnection: close\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 204 No Content\r\n", response);
        Assert.DoesNotContain("Content-Length", response);
    }

    [Theory]
    [InlineData("GARBAGE\r\n\r\n", "400")]
    [InlineData("GET x HTTP/1.1\r\nHost: h\r\n\r\n", "400")]
    [InlineData("GET / HTTP/2.0\r\nHost: h\r\n\r\n", "505")]
    [InlineData("GET / HTTP/1.1\r\nBad Header: x\r\n\r\n", "400")]
    [InlineData("GET / HTTP/1.1\r\nHost: h\r\n folded\r\n\r\n", "400")]
    [InlineData("POST / HTTP/1.1\r\nHost: h\r\nContent-Length: -1\r\n\r\n", "400")]
    [InlineData("POST / HTTP/1.1\r\nHost: h\r\nTransfer-Encoding: gzip\r\n\r\n", "501")]
    [InlineData("POST / HTTP/1.1\r\nHost: h\r\nTransfer-Encoding: chunked\r\nContent-Length: 5\r\n\r\n0\r\n\r\n", "400")]
    [InlineData("POST / HTTP/1.1\r\nHost: h\r\nTransfer-Encoding: chunked\r\n\r\nzz\r\n", "400")]
    [InlineData("POST / HTTP/1.1\r\nHost: h\r\nTransfer-Encoding: chunked\r\n\r\n3\r\nabcd\r\n0\r\n\r\n", "400")]
    [InlineData("POST / HTTP/1.1\r\nHost: h\r\nTransfer-Encoding: chunked\r\n\r\n20000\r\n", "413")]
    [InlineData("POST / HTTP/1.1\r\nHost: h\r\nContent-Length: 70000\r\n\r\n", "413")]
    public async Task Refuses_bad_requests_and_closes(string request, string status)
    {
        var response = await Raw(request);
        Assert.StartsWith($"HTTP/1.1 {status} ", response);
        Assert.Contains("Connection: close", response);
    }

    [Fact]
    public async Task Refuses_huge_headers()
    {
        var response = await Raw($"GET / HTTP/1.1\r\nHost: h\r\nX-Big: {new string('a', LoopbackHttpServer.MaxHeaderBytes)}\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 431 ", response);
    }

    [Fact]
    public void Port_in_use_throws()
    {
        var second = new LoopbackHttpServer(_server.Port, (_, _) => Task.FromResult(AgentResponse.Empty(200)));
        Assert.ThrowsAny<SocketException>(second.Start);
    }

    [Fact]
    public async Task Handler_errors_are_500()
    {
        var failing = new LoopbackHttpServer(0, (_, _) => throw new InvalidOperationException("boom"));
        failing.Start();
        try
        {
            using var http = new HttpClient();
            var response = await http.GetAsync($"http://127.0.0.1:{failing.Port}/");
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        }
        finally
        {
            await failing.StopAsync();
        }
    }

    [Fact]
    public async Task Agent_listens_on_the_configured_port()
    {
        // The port from the config file is the one the agent takes (no override).
        var port = _server.Port + 1;
        var store = new MemoryConfigStore(new AgentConfig { Port = port });
        await using var agent = AgentServer.Create(new AgentServerOptions
        {
            ConfigStore = store,
            Scanner = new() { ImageContext = TestAgent.Images() },
        });
        try
        {
            await agent.StartAsync();
        }
        catch (SocketException)
        {
            return; // Taken by something else on this machine: nothing to check.
        }
        using var http = new HttpClient();
        var response = await http.GetAsync($"http://127.0.0.1:{port}/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"paired\":false", await response.Content.ReadAsStringAsync());
        Assert.Equal(port, agent.Port);
    }
}
