using System.Diagnostics;

namespace Stapel.Client;

/// <summary>
/// The tray application: owns the sign-in state, the local capture listener and the upload queue, and
/// shows a small status menu. Starts at logon (see <see cref="Autostart"/>) and keeps running so it can
/// catch print jobs, check "may I print?" and forward everything to the server.
/// </summary>
public class TrayApp : ApplicationContext
{
    private readonly ClientConfig _cfg;
    private readonly AuthService _auth;
    private readonly Uploader _uploader;
    private readonly PrintCapture _capture;
    private readonly CancellationTokenSource _cts = new();

    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _signInItem;
    private readonly ToolStripMenuItem _signOutItem;
    private readonly ToolStripMenuItem _printerItem;
    private readonly Control _sync;              // marshals background callbacks onto the UI thread
    private readonly System.Windows.Forms.Timer _retryTimer;
    private readonly System.Windows.Forms.Timer _statusTimer;

    private bool _signedIn;
    private bool? _allowed;                       // null = unknown (offline / server unreachable)
    private string? _display;
    private int _processing;                      // 0/1 guard against overlapping queue runs

    public TrayApp(ClientConfig cfg)
    {
        _cfg = cfg;
        _auth = new AuthService(cfg);
        _uploader = new Uploader(cfg, _auth);
        _capture = new PrintCapture(cfg.ListenPort);

        _sync = new Control();
        _ = _sync.Handle;                         // force handle creation on this (UI) thread

        _statusItem = new ToolStripMenuItem("Bezig met opstarten…") { Enabled = false };
        _signInItem = new ToolStripMenuItem("Aanmelden bij Microsoft", null, (_, _) => _ = SignInAsync()) { Visible = false };
        _signOutItem = new ToolStripMenuItem("Afmelden", null, (_, _) => _ = SignOutAsync()) { Visible = false };
        _printerItem = new ToolStripMenuItem("Printer LevelPrint instellen…", null, (_, _) => SetUpPrinter(ask: false)) { Visible = false };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_printerItem);
        menu.Items.Add(_signInItem);
        menu.Items.Add(_signOutItem);
        menu.Items.Add(new ToolStripMenuItem("Open LevelPrint", null, (_, _) => OpenServer()));
        if (PackageInfo.IsPackaged)
        {
            // Store uninstall can't remove the printer (no uninstall scripts in MSIX), so offer it here.
            menu.Items.Add(new ToolStripMenuItem("Printer LevelPrint verwijderen", null, (_, _) => RemovePrinter()));
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Afsluiten", null, (_, _) => Quit()));

        _tray = new NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "LevelPrint",
            Visible = true,
            ContextMenuStrip = menu,
        };

        _retryTimer = new System.Windows.Forms.Timer { Interval = Math.Max(10, _cfg.QueueRetrySeconds) * 1000 };
        _retryTimer.Tick += (_, _) => _ = ProcessQueueAsync();
        // The heartbeat doubles as the status refresh (signed in? allowed?) and the online/offline signal.
        _statusTimer = new System.Windows.Forms.Timer { Interval = Math.Clamp(_cfg.HeartbeatSeconds, 15, 600) * 1000 };
        _statusTimer.Tick += (_, _) => _ = RefreshStatusAsync();

        _capture.JobCaptured += OnJobCaptured;
        _capture.Failed += ex => Post(() => Balloon("LevelPrint", "Kon een afdruk niet opvangen: " + ex.Message, ToolTipIcon.Warning));

        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        Paths.EnsureAll();

        if (!_cfg.IsConfigured)
        {
            _statusItem.Text = "Niet geconfigureerd (appsettings.json)";
            Balloon("LevelPrint", "De client is nog niet ingesteld (server/tenant/client-id ontbreken).", ToolTipIcon.Warning);
            return;
        }

        // Keep going if sign-in is unavailable: capture + heartbeat still work (the laptop shows up in the
        // admin as "niet aangemeld") and jobs wait in the local queue until sign-in works.
        var authOk = true;
        try { await _auth.InitAsync(); }
        catch (Exception ex) { authOk = false; _statusItem.Text = "Aanmelden niet beschikbaar: " + ex.Message; }

        try { _capture.Start(_cts.Token); }
        catch (Exception ex)
        {
            _statusItem.Text = "Kan poort " + _cfg.ListenPort + " niet openen";
            Balloon("LevelPrint", $"Kan niet op poort {_cfg.ListenPort} luisteren: {ex.Message}", ToolTipIcon.Error);
        }

        // MSIX/Store install: the app sets up its own printer (once, with a UAC prompt).
        if (!PrinterSetup.IsInstalled(_cfg.ListenPort)) SetUpPrinter(ask: true);

        _retryTimer.Start();
        _statusTimer.Start();

        await RefreshStatusAsync();
        if (!_signedIn && authOk)
            Balloon("LevelPrint", "Meld je één keer aan met Microsoft om te kunnen printen.", ToolTipIcon.Info);
        await ProcessQueueAsync();
    }

    private void OnJobCaptured(string file) => Post(() => _ = ProcessQueueAsync());

    // ---- sign in / out ----------------------------------------------------------------

    private async Task SignInAsync()
    {
        var token = await _auth.SignInAsync();
        if (token is null) { Balloon("LevelPrint", "Aanmelden geannuleerd.", ToolTipIcon.Info); return; }
        await RefreshStatusAsync();
        await ProcessQueueAsync();
    }

    private async Task SignOutAsync()
    {
        await _auth.SignOutAsync();
        await RefreshStatusAsync();
    }

    // ---- status -----------------------------------------------------------------------

    private async Task RefreshStatusAsync()
    {
        AuthToken? token = null;
        try { token = await _auth.GetSilentAsync(); } catch { /* not signed in / auth unavailable */ }
        _signedIn = token is not null;

        // Heartbeat: always sent (also when not signed in) so the laptop shows up online in the admin.
        var hb = await _uploader.HeartbeatAsync(token, QueueCount());
        if (!_signedIn)
        {
            _allowed = null;
            _display = null;
        }
        else if (hb is null || !hb.SignedIn)
        {
            _allowed = null;                                    // signed in but server unreachable / token refused
        }
        else
        {
            _allowed = hb.Allowed;
            _display = hb.Display ?? hb.User;
        }
        UpdateUi();
    }

    private static int QueueCount()
    {
        try { return Directory.Exists(Paths.Queue) ? Directory.GetFiles(Paths.Queue, "*.ps").Length : 0; }
        catch { return 0; }
    }

    private void UpdateUi()
    {
        _signInItem.Visible = !_signedIn;
        _signOutItem.Visible = _signedIn;

        string text;
        if (!_signedIn) text = "Niet aangemeld";
        else if (_allowed is null) text = $"Aangemeld als {_display ?? "?"} — server onbereikbaar";
        else if (_allowed == true) text = $"{_display} — printen toegestaan";
        else text = $"{_display} — printen staat uit";

        _statusItem.Text = text;
        _tray.Text = Trunc("LevelPrint — " + text, 63);
    }

    // ---- upload queue -----------------------------------------------------------------

    private async Task ProcessQueueAsync()
    {
        if (Interlocked.Exchange(ref _processing, 1) == 1) return;
        try
        {
            if (!_cfg.IsConfigured) return;
            var files = Directory.Exists(Paths.Queue)
                ? Directory.GetFiles(Paths.Queue, "*.ps").OrderBy(f => f).ToArray()
                : Array.Empty<string>();
            if (files.Length == 0) return;

            if (!_signedIn && await _auth.GetSilentAsync() is null)
            {
                Balloon("LevelPrint", $"{files.Length} afdruk(ken) wachten. Meld je aan met Microsoft om te printen.", ToolTipIcon.Warning);
                return;
            }

            foreach (var file in files)
            {
                UploadOutcome outcome;
                try { outcome = await _uploader.UploadAsync(file, _cts.Token); }
                catch (OperationCanceledException) { return; }

                switch (outcome)
                {
                    case UploadOutcome.Sent:
                        TryDelete(file);
                        Balloon("LevelPrint", "Afdruk verzonden. Badge aan de printer om ze vrij te geven.", ToolTipIcon.Info);
                        break;
                    case UploadOutcome.Blocked:
                        TryDelete(file);
                        Balloon("LevelPrint", "Printen staat niet aan voor je account. Vraag je beheerder.", ToolTipIcon.Warning);
                        return;
                    case UploadOutcome.NoAuth:
                        Balloon("LevelPrint", "Meld je aan met Microsoft om de wachtende afdruk te versturen.", ToolTipIcon.Warning);
                        return;                       // keep the file, stop; retry after sign-in
                    case UploadOutcome.Retry:
                        return;                       // keep the file; the retry timer will try again
                }
            }
        }
        finally
        {
            Interlocked.Exchange(ref _processing, 0);
        }
    }

    // ---- printer setup -----------------------------------------------------------------

    private void SetUpPrinter(bool ask)
    {
        if (ask)
        {
            var answer = MessageBox.Show(
                "LevelPrint zet nu eenmalig de printer \"LevelPrint\" op je laptop.\n\n" +
                "Windows vraagt daarvoor zo dadelijk om toestemming.",
                "LevelPrint", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (answer != DialogResult.OK) { _printerItem.Visible = true; return; }
        }

        var ok = PrinterSetup.RunElevated(PrinterSetup.SetupArg) && PrinterSetup.IsInstalled(_cfg.ListenPort);
        _printerItem.Visible = !ok;
        if (ok) Balloon("LevelPrint", "Printer \"LevelPrint\" staat klaar. Kies ze bij het afdrukken.", ToolTipIcon.Info);
        else Balloon("LevelPrint", "De printer is niet ingesteld. Kies \"Printer LevelPrint instellen\" in dit menu.", ToolTipIcon.Warning);
    }

    private void RemovePrinter()
    {
        if (MessageBox.Show("De printer \"LevelPrint\" van deze laptop verwijderen?", "LevelPrint",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        PrinterSetup.RunElevated(PrinterSetup.RemoveArg);
        _printerItem.Visible = !PrinterSetup.IsInstalled(_cfg.ListenPort);
    }

    // ---- helpers ----------------------------------------------------------------------

    private void OpenServer()
    {
        try { Process.Start(new ProcessStartInfo(_cfg.ServerBaseUrl) { UseShellExecute = true }); }
        catch { /* ignore */ }
    }

    private void Quit()
    {
        _cts.Cancel();
        _tray.Visible = false;
        _retryTimer.Stop();
        _statusTimer.Stop();
        ExitThread();
    }

    private void Balloon(string title, string text, ToolTipIcon icon) =>
        _tray.ShowBalloonTip(5000, title, text, icon);

    private void Post(Action action)
    {
        if (_sync.IsHandleCreated) _sync.BeginInvoke(action);
        else action();
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { /* ignore */ }
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Het ingebedde LevelPrint-icoon (blauw "LP"); valt terug op het systeemicoon.</summary>
    private static Icon LoadAppIcon()
    {
        try
        {
            using var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("app.ico");
            if (stream is not null) return new Icon(stream);
        }
        catch { /* ignore */ }
        return SystemIcons.Application;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray.Dispose();
            _sync.Dispose();
            _retryTimer.Dispose();
            _statusTimer.Dispose();
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }
}
