using System.Management;

namespace Stapel.Client;

/// <summary>
/// The real document name ("Toets wiskunde.docx") of the job Windows is sending to our port right now.
/// The PostScript itself often only carries a generic title (e.g. "MSxpsPS"), so we ask the spooler.
/// </summary>
public static class SpoolerInfo
{
    public static string? CurrentDocument(int port)
    {
        try
        {
            var printers = new List<string>();
            using (var ps = new ManagementObjectSearcher($"SELECT Name FROM Win32_Printer WHERE PortName = 'LevelPrint_{port}'"))
                foreach (ManagementObject p in ps.Get())
                    using (p) if (p["Name"] is string n) printers.Add(n);
            if (printers.Count == 0) return null;

            string? best = null;
            uint bestId = uint.MaxValue;
            using var js = new ManagementObjectSearcher("SELECT Name, Document, JobId FROM Win32_PrintJob");
            foreach (ManagementObject j in js.Get())
            {
                using (j)
                {
                    // Name is "<printer>, <jobid>"; the oldest job on our printer is the one being sent.
                    var name = j["Name"] as string ?? "";
                    if (!printers.Any(p => name.StartsWith(p + ",", StringComparison.OrdinalIgnoreCase))) continue;
                    var id = j["JobId"] is uint u ? u : uint.MaxValue;
                    if (id < bestId && j["Document"] is string doc && !string.IsNullOrWhiteSpace(doc)) { bestId = id; best = doc; }
                }
            }
            return best?.Trim();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Sidecar file with the document name, next to a queued job.</summary>
    public static string NameFile(string jobFile) => jobFile + ".name";
}
