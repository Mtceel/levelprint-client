using System.Diagnostics;

namespace Stapel.Client;

/// <summary>
/// The application: owns the sign-in state, the local capture listener and the upload queue, shows the
/// tray icon and the LevelPrint window (<see cref="MainForm"/>). Starts at logon (in the background) and
/// keeps running so it can catch print jobs, check "may I print?" and forward everything to the server.
/// </summary>
public class TrayApp : ApplicationContext
{
    private readonly ClientConfig _cfg;
    private readonly AuthService _auth;
    private readonly Uploader _uploader;
    private readonly UpdateService _updates;
    private readonly PrintCapture _capture;
    private readonly CancellationTokenSource _cts = new();
    private readonly EventWaitHandle _showSignal;

    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _signInItem;
    private readonly ToolStripMenuItem _signOutItem;
    private readonly ToolStripMenuItem _printerItem;
    private readonly Control _sync;              // marshals background callbacks onto the UI thread
    private readonly System.Windows.Forms.Timer _retryTimer;
    private readonly System.Windows.Forms.Timer _statusTimer;
    private readonly System.Windows.Forms.Timer _updateTimer;
    private MainForm? _form;

    private bool _signedIn;
    private bool? _allowed;                       // null = unknown (offline / server unreachable)
    private string? _display;
    private int _processing;                      // 0/1 guard against overlapping queue runs

    // ---- state shown in the window ------------------------------------------------------
    public event Action? StateChanged;
    public bool Configured => _cfg.IsConfigured;
    public bool SignedIn => _signedIn;
    public bool? Allowed => _allowed;
    public string? Display => _display;
    public string? Username { get; private set; }
    public bool? ServerReachable { get; private set; }   // null = not checked yet
    public DateTime? LastContact { get; private set; }
    public bool PrinterInstalled { get; private set; }
    public int Queue { get; private set; }
    public string? UpdateText { get; private set; }
    public string? NewVersion { get; private set; }
    public string ServerHost =>
        Uri.TryCreate(_cfg.ServerBaseUrl, UriKind.Absolute, out var u) ? u.Host : _cfg.ServerBaseUrl;

    public TrayApp(ClientConfig cfg, bool background, EventWaitHandle showSignal)
    {
        _cfg = cfg;
        _showSignal = showSignal;
        _auth = new AuthService(cfg);
        _uploader = new Uploader(cfg, _auth);
        _updates = new UpdateService(cfg);
        _capture = new PrintCapture(cfg.ListenPort);

        _sync = new Control();
        _ = _sync.Handle;                         // force handle creation on this (UI) thread

        var openItem = new ToolStripMenuItem("LevelPrint openen", null, (_, _) => ShowWindow()) { Font = new Font(SystemFonts.MenuFont ?? Control.DefaultFont, FontStyle.Bold) };
        _statusItem = new ToolStripMenuItem("Bezig met opstarten…") { Enabled = false };
        _signInItem = new ToolStripMenuItem("Aanmelden bij Microsoft", null, (_, _) => _ = SignInAsync()) { Visible = false };
        _signOutItem = new ToolStripMenuItem("Afmelden", null, (_, _) => _ = SignOutAsync()) { Visible = false };
        _printerItem = new ToolStripMenuItem("Printer LevelPrint instellen…", null, (_, _) => SetUpPrinter(ask: false)) { Visible = false };

        var menu = new ContextMenuStrip();
        menu.Items.Add(openItem);
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_printerItem);
        menu.Items.Add(_signInItem);
        menu.Items.Add(_signOutItem);
        menu.Items.Add(new ToolStripMenuItem("Zoek naar updates", null, (_, _) => { ShowWindow(); _ = CheckForUpdatesAsync(); }));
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
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };

        _retryTimer = new System.Windows.Forms.Timer { Interval = Math.Max(10, _cfg.QueueRetrySeconds) * 1000 };
        _retryTimer.Tick += (_, _) => _ = ProcessQueueAsync();
        // The heartbeat doubles as the status refresh (signed in? allowed?) and the online/offline signal.
        _statusTimer = new System.Windows.Forms.Timer { Interval = Math.Clamp(_cfg.HeartbeatSeconds, 15, 600) * 1000 };
        _statusTimer.Tick += (_, _) => _ = RefreshStatusAsync();
        // Auto-update: look for a new version every 2 hours and install it on its own.
        _updateTimer = new System.Windows.Forms.Timer { Interval = 2 * 60 * 60 * 1000 };
        _updateTimer.Tick += (_, _) => _ = CheckForUpdatesAsync(autoInstall: true);

        _capture.JobCaptured += OnJobCaptured;
        _capture.Failed += ex => Post(() => Balloon("LevelPrint", "Kon een afdruk niet opvangen: " + ex.Message, ToolTipIcon.Warning));

        // A second start of the app (Start menu, double-click) signals us to show the window.
        new Thread(() =>
        {
            while (!_cts.IsCancellationRequested)
            {
                try { if (_showSignal.WaitOne(1000)) Post(ShowWindow); }
                catch { return; }
            }
        }) { IsBackground = true, Name = "LevelPrint show signal" }.Start();

        if (!background) ShowWindow();
        _ = StartAsync(background);
    }

    private async Task StartAsync(bool background)
    {
        Paths.EnsureAll();
        Queue = QueueCount();

        if (!_cfg.IsConfigured)
        {
            _statusItem.Text = "Niet geconfigureerd (appsettings.json)";
            Balloon("LevelPrint", "De client is nog niet ingesteld (server/tenant/client-id ontbreken).", ToolTipIcon.Warning);
            RaiseState();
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
        PrinterInstalled = PrinterSetup.IsInstalled(_cfg.ListenPort);
        if (!PrinterInstalled && PackageInfo.IsPackaged) SetUpPrinter(ask: true);

        _retryTimer.Start();
        _statusTimer.Start();

        await RefreshStatusAsync();
        if (!_signedIn && authOk && background)
            Balloon("LevelPrint", "Meld je één keer aan met Microsoft om te kunnen printen. Klik op dit icoon.", ToolTipIcon.Info);
        await ProcessQueueAsync();
        _updateTimer.Start();
        await CheckForUpdatesAsync(autoInstall: true);
    }

    private void OnJobCaptured(string file) => Post(() => { Queue = QueueCount(); RaiseState(); _ = ProcessQueueAsync(); });

    // ---- window -------------------------------------------------------------------------

    public void ShowWindow()
    {
        if (_form is null || _form.IsDisposed) _form = new MainForm(this);
        if (!_form.Visible)
        {
            _form.Show();
            // Hidden, the overview is refreshed only every 5 minutes: fetch it fresh when the window opens.
            if (OverviewTime is null || DateTime.Now - OverviewTime.Value > TimeSpan.FromMinutes(1)) _ = RefreshStatusAsync();
        }
        if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
        _form.Activate();
        _form.BringToFront();
    }

    private void RaiseState()
    {
        UpdateUi();
        StateChanged?.Invoke();
    }

    // ---- sign in / out ----------------------------------------------------------------

    public async Task SignInAsync()
    {
        var token = await _auth.SignInAsync();
        if (token is null) { Balloon("LevelPrint", "Aanmelden geannuleerd.", ToolTipIcon.Info); return; }
        await RefreshStatusAsync();
        await ProcessQueueAsync();
    }

    public async Task SignOutAsync()
    {
        await _auth.SignOutAsync();
        await RefreshStatusAsync();
    }

    // ---- status -----------------------------------------------------------------------

    public async Task RefreshStatusAsync()
    {
        AuthToken? token = null;
        var offline = false;
        try { token = await _auth.GetSilentAsync(); }
        catch
        {
            // Microsoft unreachable (no network yet after start-up/sleep). Still signed in when an account is
            // cached: show "no connection" and retry at the next tick instead of "Niet aangemeld".
            try { offline = await _auth.HasAccountAsync(); } catch { }
        }
        _signedIn = token is not null || offline;
        if (token is not null) Username = token.Username;
        else if (!offline) Username = null;

        // Heartbeat: always sent (also when not signed in) so the laptop shows up online in the admin.
        Queue = QueueCount();
        var hb = await _uploader.HeartbeatAsync(token, Queue);
        ServerReachable = hb is not null;
        if (hb is not null) LastContact = DateTime.Now;
        MaybeAutoUpdate(hb?.LatestVersion);
        // The server sets the pace (it slows every laptop down when there are many) with ±15 % spread, so
        // laptops that started together (8:00, after a server restart) don't keep knocking at the same second.
        var secs = Math.Clamp(hb?.IntervalSeconds ?? _cfg.HeartbeatSeconds, 30, 900);
        _statusTimer.Interval = (int)(secs * 1000 * (0.85 + Random.Shared.NextDouble() * 0.3));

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
        PrinterInstalled = PrinterSetup.IsInstalled(_cfg.ListenPort);
        _printerItem.Visible = !PrinterInstalled;

        // My jobs + usage for the window: every heartbeat while the window is open, otherwise every 5 minutes
        // (it's an extra request with several queries - no need for 200 hidden windows to ask every minute).
        var windowOpen = _form is { IsDisposed: false, Visible: true };
        if (_signedIn && hb is { SignedIn: true } && (windowOpen || OverviewTime is null || DateTime.Now - OverviewTime.Value > TimeSpan.FromMinutes(5)))
        {
            var ov = await _uploader.GetOverviewAsync();
            if (ov is not null) { Overview = ov; OverviewTime = DateTime.Now; }
        }
        else if (!_signedIn)
        {
            Overview = null;
        }

        if (Demo)
        {
            _signedIn = true; _allowed = true; ServerReachable = true; LastContact = DateTime.Now;
            Overview = MyOverview.Demo(); OverviewTime = DateTime.Now;
            _display = Overview.Display; Username = Overview.User;
        }
        RaiseState();
    }

    /// <summary>LEVELPRINT_DEMO=1: show sample data (for screenshots).</summary>
    private static readonly bool Demo = Environment.GetEnvironmentVariable("LEVELPRINT_DEMO") == "1";

    /// <summary>My waiting jobs / usage from the server; null when unknown (not signed in, offline).</summary>
    public MyOverview? Overview { get; private set; }
    public DateTime? OverviewTime { get; private set; }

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
        else if (_allowed is null) text = $"Aangemeld als {_display ?? Username ?? "?"} — server onbereikbaar";
        else if (_allowed == true) text = $"{_display} — printen toegestaan";
        else text = $"{_display} — printen staat uit";

        _statusItem.Text = text;
        _tray.Text = Trunc("LevelPrint — " + text, 63);
    }

    // ---- updates ----------------------------------------------------------------------

    public async Task CheckForUpdatesAsync(bool autoInstall = false)
    {
        if (PackageInfo.IsPackaged || UpdateBusy) return;
        UpdateText = "Zoeken naar updates…";
        RaiseState();
        var info = await _updates.CheckAsync();
        if (info is null) { UpdateText = "Kon niet controleren: server niet bereikbaar"; }
        else if (info.Newer) { NewVersion = info.Version; UpdateText = $"Nieuwe versie {info.Version} beschikbaar"; }
        else { NewVersion = null; UpdateText = "Je hebt de nieuwste versie"; }
        RaiseState();

        // Install by itself, but never while a print is still waiting to be uploaded (the install restarts the app;
        // queued files survive, but don't interrupt an upload in progress). The SYSTEM task checks hash + signature.
        if (autoInstall && info is { Newer: true } && QueueCount() == 0 && _processing == 0)
        {
            Balloon("LevelPrint", $"LevelPrint wordt bijgewerkt naar versie {info.Version}…", ToolTipIcon.Info);
            InstallUpdate(silent: true);
        }
    }

    private DateTime _lastAutoUpdate = DateTime.MinValue;

    /// <summary>
    /// The heartbeat (every minute) says which client version the server offers. Newer than us: update
    /// straight away, so a new version reaches every running laptop within a minute or two. Retried at most
    /// every 10 minutes (e.g. while a print is still waiting to be uploaded, or when an install failed).
    /// </summary>
    private string? _seenVersion;
    private DateTime _seenAt;

    private void MaybeAutoUpdate(string? latest)
    {
        if (latest is null || !Version.TryParse(latest, out var lv) || !Version.TryParse(DeviceInfo.ClientVersion, out var cv)) return;
        if (lv <= cv || UpdateBusy || PackageInfo.IsPackaged) return;
        // Spread the downloads (~60 MB each) over 30 minutes: every laptop gets its own fixed slot from its
        // device id, so 200 laptops don't all pull the MSI through the tunnel in the same minute.
        if (_seenVersion != latest) { _seenVersion = latest; _seenAt = DateTime.Now; }
        var slot = TimeSpan.FromSeconds(Convert.ToInt32(DeviceInfo.DeviceId[..4], 16) % 1800);
        if (DateTime.Now - _seenAt < slot) return;
        if (DateTime.Now - _lastAutoUpdate < TimeSpan.FromMinutes(10)) return;
        if (QueueCount() > 0 || _processing != 0) return;          // don't count this as a try: retry next minute
        _lastAutoUpdate = DateTime.Now;
        _ = CheckForUpdatesAsync(autoInstall: true);
    }

    public void InstallUpdate() => InstallUpdate(silent: false);

    private void InstallUpdate(bool silent)
    {
        var started = DateTime.Now;
        var (ok, msg) = UpdateService.StartInstall(allowPrompt: !silent);
        UpdateText = ok ? "Bijwerken gestart…" : msg;
        UpdateBusy = ok;
        RaiseState();
        if (!ok) return;

        // Follow the task's progress (downloading → installing; the install closes and restarts the app).
        _updateWatch?.Dispose();
        _updateWatch = new System.Windows.Forms.Timer { Interval = 1500 };
        _updateWatch.Tick += (_, _) =>
        {
            var s = UpdateService.ReadStatus();
            if (s is { } st && st.Time >= started.AddSeconds(-5))
            {
                UpdateText = st.Message;
                if (st.State is "failed" or "uptodate" or "done") { UpdateBusy = false; _updateWatch?.Stop(); }
            }
            else if (DateTime.Now - started > TimeSpan.FromMinutes(2))
            {
                // Older update script (no status file): we can't follow it, just say it's running.
                UpdateText = "Bijwerken loopt op de achtergrond. LevelPrint start daarna vanzelf opnieuw.";
                UpdateBusy = false; _updateWatch?.Stop();
            }
            if (DateTime.Now - started > TimeSpan.FromMinutes(20)) { UpdateBusy = false; _updateWatch?.Stop(); }
            RaiseState();
        };
        _updateWatch.Start();
    }

    private System.Windows.Forms.Timer? _updateWatch;
    /// <summary>The update task is running (started from the window).</summary>
    public bool UpdateBusy { get; private set; }

    // ---- upload queue -----------------------------------------------------------------

    public async Task ProcessQueueAsync()
    {
        if (Interlocked.Exchange(ref _processing, 1) == 1) return;
        var sent = 0;
        try
        {
            if (!_cfg.IsConfigured) return;
            var files = Directory.Exists(Paths.Queue)
                ? Directory.GetFiles(Paths.Queue, "*.ps").OrderBy(f => f).ToArray()
                : Array.Empty<string>();
            if (files.Length == 0) return;

            AuthToken? silent = null;
            if (!_signedIn) { try { silent = await _auth.GetSilentAsync(); } catch { return; /* offline: retry later */ } }
            if (!_signedIn && silent is null)
            {
                Balloon("LevelPrint", $"{files.Length} afdruk(ken) wachten. Meld je aan met Microsoft om te printen.", ToolTipIcon.Warning);
                return;
            }

            foreach (var file in files)
            {
                UploadOutcome outcome;
                try { outcome = await _uploader.UploadAsync(file, _cts.Token); }
                catch (OperationCanceledException) { return; }
                catch { outcome = UploadOutcome.Retry; }      // no network: keep the job, try again later

                switch (outcome)
                {
                    case UploadOutcome.Sent:
                        TryDelete(file); TryDelete(SpoolerInfo.NameFile(file));
                        sent++;
                        Balloon("LevelPrint", "Afdruk verzonden. Badge aan de printer om ze vrij te geven.", ToolTipIcon.Info);
                        break;
                    case UploadOutcome.Blocked:
                        TryDelete(file); TryDelete(SpoolerInfo.NameFile(file));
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
            Queue = QueueCount();
            RaiseState();
            // Something was sent: refresh "waiting at the printer" so the new job shows up straight away.
            if (sent > 0 && _signedIn)
            {
                var ov = await _uploader.GetOverviewAsync();
                if (ov is not null) { Overview = ov; OverviewTime = DateTime.Now; RaiseState(); }
            }
        }
    }

    // ---- printer setup -----------------------------------------------------------------

    public void SetUpPrinter(bool ask)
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
        PrinterInstalled = ok;
        _printerItem.Visible = !ok;
        if (ok) Balloon("LevelPrint", "Printer \"LevelPrint\" staat klaar. Kies ze bij het afdrukken.", ToolTipIcon.Info);
        else Balloon("LevelPrint", "De printer is niet ingesteld. Probeer opnieuw via het LevelPrint-venster.", ToolTipIcon.Warning);
        RaiseState();
    }

    private void RemovePrinter()
    {
        if (MessageBox.Show("De printer \"LevelPrint\" van deze laptop verwijderen?", "LevelPrint",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        PrinterSetup.RunElevated(PrinterSetup.RemoveArg);
        PrinterInstalled = PrinterSetup.IsInstalled(_cfg.ListenPort);
        _printerItem.Visible = !PrinterInstalled;
        RaiseState();
    }

    // ---- helpers ----------------------------------------------------------------------

    public void OpenServer()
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
        _form?.Dispose();
        ExitThread();
    }

    public void Balloon(string title, string text, ToolTipIcon icon) =>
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
    public static Icon LoadAppIcon()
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
            _form?.Dispose();
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }
}
