using System.Threading;

namespace Stapel.Client;

internal static class Program
{
    /// <summary>Started at logon (Run key / startup task): no window, just the tray icon.</summary>
    public const string BackgroundArg = "--background";

    [STAThread]
    private static int Main(string[] args)
    {
        // Elevated helper modes (started by the app via UAC, or by an admin/Intune script).
        if (args.Length > 0)
        {
            var port = ClientConfig.Load().ListenPort;
            if (args[0].Equals(PrinterSetup.SetupArg, StringComparison.OrdinalIgnoreCase)) return PrinterSetup.Install(port);
            if (args[0].Equals(PrinterSetup.RemoveArg, StringComparison.OrdinalIgnoreCase)) return PrinterSetup.Remove(port);
        }
        var background = args.Any(a => a.Equals(BackgroundArg, StringComparison.OrdinalIgnoreCase));

        // One instance per user session. Starting it again (Start menu, double-click) shows the window
        // of the running instance instead.
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LevelPrintClientShow");
        using var mutex = new Mutex(true, @"Local\LevelPrintClient", out var isNew);
        if (!isNew)
        {
            if (!background) show.Set();
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // MSIX: autostart comes from the manifest's startup task (a Run key written from inside the
        // package would be virtualised and never seen by Explorer).
        if (!PackageInfo.IsPackaged) Autostart.Ensure();
        Application.Run(new TrayApp(ClientConfig.Load(), background, show));
        return 0;
    }
}
