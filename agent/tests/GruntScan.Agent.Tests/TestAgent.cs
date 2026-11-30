using System.Net.Http.Json;
using GruntScan.Agent.Config;
using GruntScan.Agent.Pairing;
using Microsoft.Extensions.Time.Testing;
using NAPS2.Images;
using NAPS2.Scan;

namespace GruntScan.Agent.Tests;

/// <summary>The real agent server on a free loopback port, addressed as http://127.0.0.1:&lt;port&gt;.</summary>
public sealed class TestAgent : IAsyncDisposable
{
    public const string Site = "https://grunt.example.gov.ua";
    public const string OtherSite = "https://evil.example";

    private TestAgent(AgentServer server, MemoryConfigStore store, FakeTimeProvider time)
    {
        Server = server;
        Store = store;
        Time = time;
        Client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };
        server.Pairing.Started += r =>
        {
            lock (Shown)
                Shown.Add(r);
        };
    }

    public AgentServer Server { get; }
    public MemoryConfigStore Store { get; }
    public FakeTimeProvider Time { get; }
    public HttpClient Client { get; }
    public int Port => Server.Port;

    /// <summary>Codes the agent "showed in its window".</summary>
    public List<PairingRequest> Shown { get; } = [];

    /// <summary>GDI+ on .NET Framework (Windows), Skia elsewhere — as the shells do.</summary>
    public static ImageContext Images() =>
#if NETFRAMEWORK
        new NAPS2.Images.Gdi.GdiImageContext();
#else
        new NAPS2.Images.Skia.SkiaImageContext();
#endif

    public static async Task<TestAgent> Start(params Driver[] drivers)
    {
        var store = new MemoryConfigStore();
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-11-29T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var server = AgentServer.Create(new AgentServerOptions
        {
            ConfigStore = store,
            Time = time,
            Port = 0,
            Scanner = new() { ImageContext = Images(), Drivers = drivers.Length > 0 ? drivers : [Driver.Sane] },
        });
        await server.StartAsync();
        return new TestAgent(server, store, time);
    }

    public static HttpRequestMessage Request(
        HttpMethod method, string path, string? origin = Site, string? token = null, object? json = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        if (token is not null)
            request.Headers.Authorization = new("Bearer", token);
        if (json is not null)
            request.Content = JsonContent.Create(json);
        return request;
    }

    public Task<HttpResponseMessage> Send(
        HttpMethod method, string path, string? origin = Site, string? token = null, object? json = null) =>
        Client.SendAsync(Request(method, path, origin, token, json));

    /// <summary>Full pairing as the dialog does it; returns the token.</summary>
    public async Task<string> Pair(string origin = Site)
    {
        var start = await Send(HttpMethod.Post, "/pair", origin);
        start.EnsureSuccessStatusCode();
        var pairingId = (await start.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["pairing_id"];
        string code;
        lock (Shown)
            code = Shown.Single(r => r.Id == pairingId).Code;
        var confirm = await Send(HttpMethod.Post, "/pair/confirm", origin, json: new { pairing_id = pairingId, code });
        confirm.EnsureSuccessStatusCode();
        return (await confirm.Content.ReadFromJsonAsync<Dictionary<string, string>>())!["token"];
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Server.DisposeAsync();
    }
}
