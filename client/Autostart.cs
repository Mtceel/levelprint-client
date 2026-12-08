using Microsoft.Win32;

namespace Stapel.Client;

/// <summary>
/// Starts the client at logon, in the background (tray only). The MSI writes the machine-wide HKLM Run
/// value; only when that is missing (script install / copied exe) the per-user Run key is used.
/// Self-healing: re-applied on each start.
/// </summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LevelPrintClient";

    public static void Ensure()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;

            using var machine = Registry.LocalMachine.OpenSubKey(RunKey);
            var machineWide = machine?.GetValue(ValueName) is string;

            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (key is null) return;
            if (machineWide)
            {
                // Avoid starting twice at logon.
                if (key.GetValue(ValueName) is not null) key.DeleteValue(ValueName, throwOnMissingValue: false);
                return;
            }
            var wanted = $"\"{exe}\" {Program.BackgroundArg}";
            if (key.GetValue(ValueName) as string != wanted)
                key.SetValue(ValueName, wanted);
        }
        catch { /* autostart is best-effort */ }
    }
}
