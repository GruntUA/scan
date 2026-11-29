using System.Net;
using System.Net.Sockets;
using GruntScan.Agent.Config;

namespace GruntScan.Agent.Tests;

/// <summary>The real listener: loopback only, Host check against the real port.</summary>
public sealed class KestrelSmokeTests
{
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Fact]
    public async Task Serves_status_on_loopback()
    {
        var port = FreePort();
        await using var server = AgentServer.Create(new AgentServerOptions
        {
            ConfigStore = new MemoryConfigStore(),
            Port = port,
            Scanner = new() { ImageContext = new NAPS2.Images.Skia.SkiaImageContext() },
        });
        await server.StartAsync();
        using var http = new HttpClient();
        var response = await http.GetAsync($"http://127.0.0.1:{port}/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"paired\":false", await response.Content.ReadAsStringAsync());
        await server.StopAsync();
    }
}
