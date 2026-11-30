namespace GruntScan.Agent.Windows;

/// <summary>
/// The agent's icon (Assets/icon.ico, built from icon.svg; 16 and 20 px drawn on the pixel grid).
/// One instance each for the process lifetime: the tray and every window share them.
/// </summary>
internal static class AppIcon
{
    private const string Resource = "GruntScan.Agent.Windows.icon.ico";

    private static readonly Lazy<Icon> s_window = new(() => Load(null));
    private static readonly Lazy<Icon> s_tray = new(() => Load(SystemInformation.SmallIconSize));

    /// <summary>All sizes: Windows picks the title bar and Alt+Tab ones.</summary>
    public static Icon Window => s_window.Value;

    /// <summary>The notification area's small icon size at the system DPI.</summary>
    public static Icon Tray => s_tray.Value;

    private static Icon Load(Size? size)
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"Missing resource {Resource}");
        return size is { } s ? new Icon(stream, s) : new Icon(stream);
    }
}
