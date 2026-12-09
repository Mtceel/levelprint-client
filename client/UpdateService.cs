using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Json;

namespace Stapel.Client;

public record UpdateInfo(string Version, bool Newer);

/// <summary>
/// "Zoek naar updates" in the window. Checking = reading {server}/clientupdate/version.json.
/// Installing is done by the SYSTEM scheduled task "LevelPrint Client Update" (update-check.ps1), which
/// verifies hash + signature first; the app only starts that task (users are allowed to, see ca-install.ps1).
/// </summary>
public class UpdateService
{
    public const string TaskName = "LevelPrint Client Update";
    private readonly HttpClient _http;

    public UpdateService(ClientConfig cfg)
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(cfg.ServerBaseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(20),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("LevelPrintClient/" + DeviceInfo.ClientVersion);
    }

    /// <summary>Latest published version, or null when the server can't be reached.</summary>
    public async Task<UpdateInfo?> CheckAsync()
    {
        try
        {
            var dto = await _http.GetFromJsonAsync<VersionDto>("clientupdate/version.json");
            if (dto?.version is null || !Version.TryParse(dto.version, out var remote)) return null;
            Version.TryParse(DeviceInfo.ClientVersion, out var local);
            return new UpdateInfo(dto.version, local is null || remote > local);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Start the update task. Falls back to a UAC prompt on installs where users may not start it.</summary>
    public static (bool Ok, string Message) StartInstall(bool allowPrompt = true)
    {
        var args = $"/run /tn \"{TaskName}\"";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p is not null && p.WaitForExit(15000) && p.ExitCode == 0) return (true, "");
        }
        catch { /* fall through to elevated attempt */ }
        // Automatic update: never pop a UAC prompt; the daily SYSTEM task will pick it up.
        if (!allowPrompt) return (false, "Update volgt automatisch.");

        try
        {
            using var q = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (q is not null) { q.WaitForExit(); if (q.ExitCode == 0) return (true, ""); }
        }
        catch (Win32Exception)
        {
            return (false, "Bijwerken geannuleerd.");
        }
        return (false, "De updatetaak kon niet gestart worden. Installeer de nieuwe versie opnieuw.");
    }

    private record VersionDto(string? version);

    /// <summary>
    /// Progress of the SYSTEM update task, from %ProgramData%\LevelPrint\update-status.txt
    /// ("state|message|time", written by update-check.ps1 v0.13+). Null when there is none.
    /// </summary>
    public static (string State, string Message, DateTime Time)? ReadStatus()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LevelPrint", "update-status.txt");
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            var parts = (sr.ReadLine() ?? "").Split('|');
            if (parts.Length < 3 || !DateTime.TryParse(parts[2], out var t)) return null;
            return (parts[0], parts[1], t);
        }
        catch
        {
            return null;
        }
    }
}
