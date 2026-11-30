using GruntScan.Agent.Config;
using GruntScan.Agent.Http;

namespace GruntScan.Agent.Tests;

public sealed class ConfigTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "grunt-scan-agent-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void File_store_round_trips_and_keeps_only_hashes()
    {
        var path = Path.Combine(_dir, "sub", "config.json");
        var registry = new OriginRegistry(new JsonFileConfigStore(path), TimeProvider.System);
        Assert.Equal(AgentConfig.DefaultPort, registry.Port);
        var token = registry.Pair("https://a.example");

        var text = File.ReadAllText(path);
        Assert.DoesNotContain(token, text);
        Assert.Contains("\"token_hash\"", text);
#if NET
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
#endif

        var reloaded = new OriginRegistry(new JsonFileConfigStore(path), TimeProvider.System);
        Assert.True(reloaded.IsValid("https://a.example", token));
        Assert.False(reloaded.IsValid("https://a.example", token + "x"));
    }

    [Fact]
    public void Port_comes_from_the_file()
    {
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, """{ "port": 47999 }""");
        Assert.Equal(47999, new OriginRegistry(new JsonFileConfigStore(path), TimeProvider.System).Port);
    }

    [Fact]
    public void Broken_file_is_moved_aside()
    {
        var path = Path.Combine(_dir, "config.json");
        File.WriteAllText(path, "{ not json");
        var config = new JsonFileConfigStore(path).Load();
        Assert.Empty(config.Origins);
        Assert.False(File.Exists(path));
        Assert.Single(Directory.GetFiles(_dir, "config.json.broken-*"));
    }

    [Theory]
    [InlineData("https://Site.Example", "https://site.example")]
    [InlineData("https://site.example:443", "https://site.example")]
    [InlineData("http://localhost:5173", "http://localhost:5173")]
    [InlineData("https://сайт.укр", "https://xn--80aswg.xn--j1amh")]
    [InlineData("null", null)]
    [InlineData("ftp://site.example", null)]
    [InlineData("https://user@site.example", null)]
    [InlineData("https://site.example/x", null)]
    [InlineData("", null)]
    public void Origins_are_normalized(string raw, string? expected) =>
        Assert.Equal(expected, Origins.Normalize(raw));
}
