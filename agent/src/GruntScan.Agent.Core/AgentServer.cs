using System.Net;
using System.Text.Json;
using GruntScan.Agent.Config;
using GruntScan.Agent.Http;
using GruntScan.Agent.Pairing;
using GruntScan.Agent.Scanning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GruntScan.Agent;

public sealed class AgentServerOptions
{
    public required IConfigStore ConfigStore { get; init; }

    /// <summary>Overrides the port from the config (tests, <c>--port</c>).</summary>
    public int? Port { get; init; }

    public required ScannerOptions Scanner { get; init; }

    public TimeProvider Time { get; init; } = TimeProvider.System;

    public Action<ILoggingBuilder>? ConfigureLogging { get; init; }
}

/// <summary>
/// The agent without any UI: HTTP API on <c>127.0.0.1:&lt;port&gt;</c>, pairing, NAPS2 scanning.
/// A shell (Windows tray, console) shows <see cref="Pairing"/> codes and keeps it running.
/// </summary>
public sealed class AgentServer : IAsyncDisposable
{
    private AgentServer(WebApplication app, int port)
    {
        App = app;
        Port = port;
        Origins = app.Services.GetRequiredService<OriginRegistry>();
        Pairing = app.Services.GetRequiredService<PairingService>();
        Jobs = app.Services.GetRequiredService<ScanJobManager>();
        Scanner = app.Services.GetRequiredService<Scanner>();
    }

    public WebApplication App { get; }
    public int Port { get; }
    public OriginRegistry Origins { get; }
    public PairingService Pairing { get; }
    public ScanJobManager Jobs { get; }
    public Scanner Scanner { get; }

    /// <param name="configure">Extra host setup — tests swap Kestrel for <c>UseTestServer()</c>.</param>
    public static AgentServer Create(AgentServerOptions options, Action<WebApplicationBuilder>? configure = null)
    {
        var registry = new OriginRegistry(options.ConfigStore, options.Time);
        var port = options.Port ?? registry.Port;

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        options.ConfigureLogging?.Invoke(builder.Logging);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 64 * 1024;
            kestrel.Listen(IPAddress.Loopback, port);
        });
        builder.Services.Configure<JsonOptions>(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            o.SerializerOptions.TypeInfoResolverChain.Insert(0, AgentJson.Default);
        });
        builder.Services.AddSingleton(options.Time);
        builder.Services.AddSingleton(registry);
        builder.Services.AddSingleton(new AgentEndpointsOptions(port));
        builder.Services.AddSingleton<PairingService>();
        builder.Services.AddSingleton(sp => new Scanner(new ScannerOptions
        {
            ImageContext = options.Scanner.ImageContext,
            Drivers = options.Scanner.Drivers,
            ConfigureContext = options.Scanner.ConfigureContext,
            DialogParent = options.Scanner.DialogParent,
            DeviceSearchTimeout = options.Scanner.DeviceSearchTimeout,
            Logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger<Scanner>(),
        }));
        builder.Services.AddSingleton(sp => new ScanJobManager(
            sp.GetRequiredService<Scanner>(), options.Time,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger<ScanJobManager>()));
        configure?.Invoke(builder);

        var app = builder.Build();
        app.UseMiddleware<LoopbackGuard>();
        AgentEndpoints.Map(app);
        return new AgentServer(app, port);
    }

    public Task StartAsync(CancellationToken cancel = default) => App.StartAsync(cancel);

    public Task StopAsync(CancellationToken cancel = default) => App.StopAsync(cancel);

    public async ValueTask DisposeAsync() => await App.DisposeAsync();
}
