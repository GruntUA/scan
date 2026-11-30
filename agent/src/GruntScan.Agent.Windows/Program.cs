using System.Globalization;
using GruntScan.Agent.Config;

namespace GruntScan.Agent.Windows;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Installed "only for me" earlier, then IT installed it for all users: the all-users copy
        // wins (it is the one IT updates). Started here — it quits by itself if already running.
        if (Autostart.OtherManagedExe is { } managed)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(managed) { UseShellExecute = false });
            return 0;
        }

        using var mutex = new Mutex(initiallyOwned: true, @"Local\GruntScanAgent", out var firstInstance);
        if (!firstInstance)
            return 0;

        var uk = new CultureInfo("uk-UA");
        CultureInfo.DefaultThreadCurrentUICulture = uk;
        CultureInfo.CurrentUICulture = uk;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var store = new JsonFileConfigStore(JsonFileConfigStore.DefaultPath());
        // First run of a hand-copied agent: start with Windows from now on (the tray menu turns it
        // off). Installed by IT, the installer's HKLM entry already does it — Enable() is a no-op.
        if (!store.Exists && !args.Contains("--no-autostart"))
            Autostart.Enable();

        using var tray = TrayApp.TryStart(store);
        if (tray is null)
            return 1;
        Application.Run(tray);
        return 0;
    }
}
