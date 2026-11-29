using System.Globalization;
using GruntScan.Agent;
using GruntScan.Agent.Config;
using GruntScan.Agent.Scanning;
using Microsoft.Extensions.Logging;
using NAPS2.Images.Skia;

// grunt-scan-agent [--port N] [--config PATH | --memory]
int? port = null;
string? configPath = null;
var memory = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--port" when i + 1 < args.Length:
            port = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--config" when i + 1 < args.Length:
            configPath = args[++i];
            break;
        case "--memory":
            memory = true;
            break;
        default:
            Console.Error.WriteLine("grunt-scan-agent [--port N] [--config PATH | --memory]");
            return 2;
    }
}

// NAPS2 error messages come in the UI culture; it ships Ukrainian resources.
CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("uk-UA");

IConfigStore store = memory ? new MemoryConfigStore() : new JsonFileConfigStore(configPath ?? JsonFileConfigStore.DefaultPath());
await using var server = AgentServer.Create(new AgentServerOptions
{
    ConfigStore = store,
    Port = port,
    Scanner = new ScannerOptions { ImageContext = new SkiaImageContext() },
    ConfigureLogging = logging => logging.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning),
});
server.Pairing.Started += r =>
    Console.WriteLine($"\n  Сайт {r.Origin} хоче підключитися до сканера.\n  Код для введення на сайті: {r.Code}\n");
server.Pairing.Ended += (r, end) => Console.WriteLine($"  Спарювання з {r.Origin}: {end}");
server.Origins.Changed += () =>
    Console.WriteLine($"  Спарені сайти: {string.Join(", ", server.Origins.List().Select(o => o.Origin))}");

await server.StartAsync();
Console.WriteLine($"{AgentInfo.Name} {AgentInfo.Version} — http://127.0.0.1:{server.Port}  (Ctrl+C — вихід)");
if (store is JsonFileConfigStore file)
    Console.WriteLine($"Конфіг: {file.Path}");

var done = new TaskCompletionSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    done.TrySetResult();
};
await done.Task;
await server.StopAsync();
return 0;
