using Microsoft.Win32;

namespace Stapel.Client;

/// <summary>Starts the client at logon via the per-user Run key. Self-healing: re-applied each start.</summary>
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
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey);
            var wanted = $"\"{exe}\"";
            if (key?.GetValue(ValueName) as string != wanted)
                key?.SetValue(ValueName, wanted);
        }
        catch { /* autostart is best-effort */ }
    }
}
