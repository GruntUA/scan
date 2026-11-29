using System.Text.Json;
using System.Text.Json.Serialization;

namespace GruntScan.Agent.Config;

public interface IConfigStore
{
    AgentConfig Load();

    void Save(AgentConfig config);
}

internal static class ConfigJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static AgentConfig Clone(AgentConfig config) =>
        JsonSerializer.Deserialize<AgentConfig>(JsonSerializer.Serialize(config, Options), Options)!;
}

/// <summary>Config kept in memory only (tests, throwaway runs).</summary>
public sealed class MemoryConfigStore(AgentConfig? initial = null) : IConfigStore
{
    private AgentConfig _config = ConfigJson.Clone(initial ?? new AgentConfig());

    public AgentConfig Load() => ConfigJson.Clone(_config);

    public void Save(AgentConfig config) => _config = ConfigJson.Clone(config);
}

/// <summary>
/// Config in a JSON file in the user's profile. Writes go through a temp file so a crash never
/// leaves half a config; a file that cannot be read is moved aside and the agent starts clean
/// (the sites just pair again).
/// </summary>
public sealed class JsonFileConfigStore(string path) : IConfigStore
{
    public string Path { get; } = path;

    public bool Exists => File.Exists(Path);

    /// <summary>
    /// <c>%APPDATA%\Grunt\ScanAgent\config.json</c> on Windows,
    /// <c>$XDG_CONFIG_HOME/grunt-scan-agent/config.json</c> elsewhere.
    /// </summary>
    public static string DefaultPath()
    {
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return System.IO.Path.Combine(appData, "Grunt", "ScanAgent", "config.json");
        }
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(xdg))
            xdg = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return System.IO.Path.Combine(xdg, "grunt-scan-agent", "config.json");
    }

    public AgentConfig Load()
    {
        if (!File.Exists(Path))
            return new AgentConfig();
        try
        {
            return JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(Path), ConfigJson.Options)
                ?? new AgentConfig();
        }
        catch (JsonException)
        {
            File.Move(Path, $"{Path}.broken-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            return new AgentConfig();
        }
    }

    public void Save(AgentConfig config)
    {
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, ConfigJson.Options));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, Path, overwrite: true);
    }
}
