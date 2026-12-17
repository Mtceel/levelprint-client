using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace Stapel.Client;

/// <summary>
/// Creates/removes the virtual printer "LevelPrint" (inbox PostScript driver + RAW TCP/IP port to
/// 127.0.0.1:ListenPort) without any script, so it also works with Smart App Control on.
/// The MSI does this in its custom action; the MSIX (Store) version does it from the app: the tray app
/// checks at start and, if needed, restarts itself elevated once with <c>--setup-printer</c>.
/// </summary>
public static class PrinterSetup
{
    public const string PrinterName = "LevelPrint";
    /// <summary>Inbox colour PostScript driver (Windows' own, signed): colour + A3.</summary>
    public const string ColorDriverName = "MS Publisher Color Printer";
    /// <summary>Fallback: inbox, black-and-white, Letter/A4 only.</summary>
    public const string DriverName = "Microsoft PS Class Driver";
    public const string SetupArg = "--setup-printer";
    public const string RemoveArg = "--remove-printer";

    public static string PortName(int port) => $"LevelPrint_{port}";

    /// <summary>Printer present and pointing at our port? (no admin needed)</summary>
    public static bool IsInstalled(int port)
    {
        try
        {
            using var s = new ManagementObjectSearcher(
                $"SELECT Name, PortName FROM Win32_Printer WHERE Name = '{PrinterName}'");
            foreach (ManagementObject p in s.Get())
                using (p)
                    if (string.Equals(p["PortName"] as string, PortName(port), StringComparison.OrdinalIgnoreCase))
                        return true;
        }
        catch { /* WMI unavailable: assume missing */ }
        return false;
    }

    /// <summary>Run this exe elevated with the given argument (UAC prompt). True when it succeeded.</summary>
    public static bool RunElevated(string arg)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            using var p = Process.Start(new ProcessStartInfo(exe, arg) { UseShellExecute = true, Verb = "runas" });
            if (p is null) return false;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;                                   // user said "No" on the UAC prompt
        }
    }

    /// <summary>Elevated part: driver + port + printer, idempotent. Returns a process exit code.</summary>
    public static int Install(int port)
    {
        try
        {
            var driver = EnsureDriver();
            EnsurePort(port);
            EnsurePrinter(port, driver);
            SetDefaults();
            Log($"install ok: driver {driver}");
            return 0;
        }
        catch (Exception ex)
        {
            Log("install: " + ex);
            return 1;
        }
    }

    public static int Remove(int port)
    {
        var rc = 0;
        try { Delete($"SELECT * FROM Win32_Printer WHERE Name = '{PrinterName}'"); }
        catch (Exception ex) { Log("remove printer: " + ex); rc = 1; }
        // The spooler releases the port only once the printer is fully gone: retry for a few seconds.
        for (var attempt = 1; ; attempt++)
        {
            try { Delete($"SELECT * FROM Win32_TCPIPPrinterPort WHERE Name = '{PortName(port)}'"); break; }
            catch (Exception ex)
            {
                if (attempt >= 10) { Log("remove port: " + ex); rc = 1; break; }
                Thread.Sleep(1000);
            }
        }
        return rc;
    }

    /// <summary>
    /// The colour driver that ships with Windows (signed, so no extra trust needed); the black-and-white
    /// Microsoft PS Class Driver only when that one is missing. Own unsigned drivers are refused by Windows.
    /// </summary>
    private static string EnsureDriver()
    {
        foreach (var name in new[] { ColorDriverName, DriverName })
        {
            // Inbox driver from the driver store; no-op when already installed.
            if (InstallPrinterDriverFromPackage(null, null, name, null, 0) || Marshal.GetLastWin32Error() == 0) return name;
            Log($"driver {name} niet gelukt (fout {Marshal.GetLastWin32Error()})");
        }
        throw new InvalidOperationException("Geen printerdriver kunnen installeren.");
    }

    /// <summary>A4 and colour as the printer's defaults (the colour driver starts on Letter).</summary>
    private static void SetDefaults()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -Command \"Set-PrintConfiguration -PrinterName '{PrinterName}' -PaperSize A4 -Color $true\"")
                { UseShellExecute = false, CreateNoWindow = true });
            if (p is not null && !p.WaitForExit(30000)) p.Kill();
        }
        catch (Exception ex) { Log("standaardinstellingen: " + ex.Message); }
    }

    private static void EnsurePort(int port)
    {
        var name = PortName(port);
        using (var s = new ManagementObjectSearcher($"SELECT Name FROM Win32_TCPIPPrinterPort WHERE Name = '{name}'"))
            if (s.Get().Count > 0) return;

        using var cls = new ManagementClass(@"root\cimv2", "Win32_TCPIPPrinterPort", null);
        using var p = cls.CreateInstance();
        p["Name"] = name;
        p["Protocol"] = 1;                                  // RAW
        p["HostAddress"] = "127.0.0.1";
        p["PortNumber"] = port;
        p["SNMPEnabled"] = false;
        p.Put();
    }

    private static void EnsurePrinter(int port, string driver)
    {
        var portName = PortName(port);
        using (var s = new ManagementObjectSearcher($"SELECT * FROM Win32_Printer WHERE Name = '{PrinterName}'"))
            foreach (ManagementObject existing in s.Get())
                using (existing)
                {
                    existing["PortName"] = portName;
                    existing["DriverName"] = driver;
                    existing.Put();
                    return;
                }

        using var cls = new ManagementClass(@"root\cimv2", "Win32_Printer", null);
        using var p = cls.CreateInstance();
        p["DeviceID"] = PrinterName;
        p["DriverName"] = driver;
        p["PortName"] = portName;
        p["Network"] = false;
        p["Shared"] = false;
        p.Put();
    }

    private static void Delete(string wql)
    {
        using var s = new ManagementObjectSearcher(wql);
        foreach (ManagementObject o in s.Get())
            using (o) o.Delete();
    }

    private static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Paths.Root);
            File.AppendAllText(Path.Combine(Paths.Root, "printer-setup.log"), $"{DateTime.Now:s} {line}{Environment.NewLine}");
        }
        catch { /* ignore */ }
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool InstallPrinterDriverFromPackage(
        string? pszServer, string? pszInfPath, string pszDriverName, string? pszEnvironment, uint dwFlags);
}
