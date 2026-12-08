using System.Threading;

namespace Stapel.Client;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Elevated helper modes (started by the tray app via UAC, or by an admin/Intune script).
        if (args.Length > 0)
        {
            var port = ClientConfig.Load().ListenPort;
            if (args[0].Equals(PrinterSetup.SetupArg, StringComparison.OrdinalIgnoreCase)) return PrinterSetup.Install(port);
            if (args[0].Equals(PrinterSetup.RemoveArg, StringComparison.OrdinalIgnoreCase)) return PrinterSetup.Remove(port);
        }

        // One instance per user session.
        using var mutex = new Mutex(true, @"Local\LevelPrintClient", out var isNew);
        if (!isNew) return 0;

        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // MSIX: autostart comes from the manifest's startup task (a Run key written from inside the
        // package would be virtualised and never seen by Explorer).
        if (!PackageInfo.IsPackaged) Autostart.Ensure();
        Application.Run(new TrayApp(ClientConfig.Load()));
        return 0;
    }
}
