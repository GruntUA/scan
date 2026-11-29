namespace GruntScan.Agent.Config;

/// <summary>What the agent keeps between runs: its port and the sites paired with it.</summary>
public sealed class AgentConfig
{
    public const int DefaultPort = 47380;

    public int Port { get; set; } = DefaultPort;

    public List<PairedOrigin> Origins { get; set; } = [];
}

public sealed class PairedOrigin
{
    /// <summary>Normalized origin: <c>https://host[:port]</c>.</summary>
    public required string Origin { get; set; }

    /// <summary>SHA-256 of the token (hex). The token itself is never stored.</summary>
    public required string TokenHash { get; set; }

    public DateTimeOffset PairedAt { get; set; }
}
