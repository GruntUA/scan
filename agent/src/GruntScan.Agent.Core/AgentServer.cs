using GruntScan.Agent.Config;
using GruntScan.Agent.Http;
using GruntScan.Agent.Pairing;
using GruntScan.Agent.Scanning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GruntScan.Agent;

public sealed class AgentServerOptions
{
    public required IConfigStore ConfigStore { get; init; }

    /// <summary>Overrides the port from the config (tests, <c>--port</c>); 0 — any free port.</summary>
    public int? Port { get; init; }

    public required ScannerOptions Scanner { get; init; }

    public TimeProvider Time { get; init; } = TimeProvider.System;

    public ILoggerFactory LoggerFactory { get; init; } = NullLoggerFactory.Instance;
}

/// <summary>
/// The agent without any UI: HTTP API on <c>127.0.0.1:&lt;port&gt;</c>, pairing, NAPS2 scanning.
/// A shell (Windows tray, console) shows <see cref="Pairing"/> codes and keeps it running.
/// </summary>
public sealed class AgentServer : IAsyncDisposable
{
    private readonly LoopbackHttpServer _http;
    private readonly LoopbackGuard _guard;
    private readonly Router _router = new();

    private AgentServer(AgentServerOptions options)
    {
        Origins = new OriginRegistry(options.ConfigStore, options.Time);
        Pairing = new PairingService(Origins, options.Time);
        Scanner = new Scanner(new ScannerOptions
        {
            ImageContext = options.Scanner.ImageContext,
            Drivers = options.Scanner.Drivers,
            ConfigureContext = options.Scanner.ConfigureContext,
            DialogParent = options.Scanner.DialogParent,
            DeviceSearchTimeout = options.Scanner.DeviceSearchTimeout,
            Logger = options.LoggerFactory.CreateLogger<Scanner>(),
        });
        Jobs = new ScanJobManager(Scanner, options.Time, options.LoggerFactory.CreateLogger<ScanJobManager>());
        _http = new LoopbackHttpServer(
            options.Port ?? Origins.Port, Handle, options.LoggerFactory.CreateLogger<LoopbackHttpServer>());
        _guard = new LoopbackGuard(Origins, () => _http.Port);
        AgentEndpoints.Map(_router, Origins, Pairing, Scanner, Jobs);
    }

    /// <summary>The port it listens on (the real one after <see cref="StartAsync"/> when asked for 0).</summary>
    public int Port => _http.Port;

    public OriginRegistry Origins { get; }
    public PairingService Pairing { get; }
    public ScanJobManager Jobs { get; }
    public Scanner Scanner { get; }

    public static AgentServer Create(AgentServerOptions options) => new(options);

    /// <exception cref="System.Net.Sockets.SocketException">The port is taken.</exception>
    public Task StartAsync()
    {
        _http.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync() => _http.StopAsync();

    public async ValueTask DisposeAsync()
    {
        await _http.StopAsync().ConfigureAwait(false);
        Jobs.Dispose();
        Scanner.Dispose();
    }

    private async Task<AgentResponse> Handle(AgentRequest request, CancellationToken cancel)
    {
        var response = _guard.Check(request) ?? await _router.Dispatch(request, cancel).ConfigureAwait(false);
        response.Headers["Cache-Control"] = "no-store";
        if (request.AllowedOrigin is { } origin)
        {
            response.Headers["Access-Control-Allow-Origin"] = origin;
            response.Headers["Vary"] = "Origin";
        }
        return response;
    }
}
