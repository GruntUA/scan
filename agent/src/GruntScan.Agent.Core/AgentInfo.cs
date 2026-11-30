using System.Reflection;

namespace GruntScan.Agent;

public static class AgentInfo
{
    public const string Name = "Ґрунт Сканер";

    /// <summary>Agent version without the build metadata (<c>0.1.0</c>, not <c>0.1.0+sha</c>).</summary>
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var info = typeof(AgentInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (info is null or "")
            return typeof(AgentInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        var plus = info.IndexOf('+');
        return plus < 0 ? info : info.Substring(0, plus);
    }
}
