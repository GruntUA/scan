using Microsoft.Win32;

namespace GruntScan.Agent.Windows;

/// <summary>
/// Start with Windows. Installed for all users (IT, admin rights), the installer sets it in
/// <c>HKLM\…\Run</c> — then the agent only shows it. Installed "only for me" (no admin) or a copy
/// run by hand: <c>HKCU\…\Run</c>, the same value the tray menu turns on and off.
/// </summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "GruntScanAgent";

    private static string Command => $"\"{Application.ExecutablePath}\"";

    /// <summary>Set by the installer for all users; the tray cannot change it.</summary>
    public static bool IsManaged
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string { Length: > 0 };
        }
    }

    /// <summary>The all-users copy IT installed, if it is not this one (and still on disk).</summary>
    public static string? OtherManagedExe
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(RunKey);
            if (key?.GetValue(ValueName) is not string { Length: > 0 } command)
                return null;
            var exe = command.Trim().Trim('"');
            return File.Exists(exe)
                && !string.Equals(Path.GetFullPath(exe), Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                ? exe
                : null;
        }
    }

    public static bool IsEnabled => IsManaged || IsEnabledForUser;

    private static bool IsEnabledForUser
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value
                && string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Enable()
    {
        if (IsManaged)
            return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, Command);
    }

    public static void Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
