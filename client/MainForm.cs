namespace Stapel.Client;

/// <summary>
/// The LevelPrint window: account, may-I-print, printer, server, queue and version/updates, each with
/// its action button. Opened from the tray icon, the Start menu shortcut, or by starting the app again.
/// Closing it only hides it; the app keeps running in the tray to catch print jobs.
/// </summary>
public class MainForm : Form
{
    private static readonly Color Blue = Color.FromArgb(37, 99, 235);
    private static readonly Color Green = Color.FromArgb(22, 163, 74);
    private static readonly Color Red = Color.FromArgb(220, 38, 38);
    private static readonly Color Orange = Color.FromArgb(217, 119, 6);
    private static readonly Color Gray = Color.FromArgb(107, 114, 128);
    private static readonly Color Line = Color.FromArgb(229, 231, 235);

    private readonly TrayApp _app;
    private readonly Row _account, _allowed, _printer, _server, _queue, _version;
    private static bool _hintShown;

    public MainForm(TrayApp app)
    {
        _app = app;
        Text = "LevelPrint";
        Icon = TrayApp.LoadAppIcon();
        Font = new Font("Segoe UI", 9.75f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.White;
        ClientSize = new Size(500, 574);
        AutoScaleMode = AutoScaleMode.Dpi;

        // --- header ---------------------------------------------------------------------------
        var header = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = Blue };
        var logo = new PictureBox
        {
            Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom,
            Size = new Size(44, 44), Location = new Point(20, 17), BackColor = Color.Transparent,
        };
        var title = new Label
        {
            Text = "LevelPrint", ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 16f),
            AutoSize = true, Location = new Point(74, 12), BackColor = Color.Transparent,
        };
        var subtitle = new Label
        {
            Text = "Printen via je laptop · Level X", ForeColor = Color.FromArgb(219, 234, 254),
            AutoSize = true, Location = new Point(77, 46), BackColor = Color.Transparent,
        };
        header.Controls.AddRange(new Control[] { logo, title, subtitle });

        // --- rows -----------------------------------------------------------------------------
        var list = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(16, 10, 16, 0), AutoScroll = false,
        };
        _account = new Row("Account");
        _allowed = new Row("Mag ik printen?");
        _printer = new Row("Printer \"LevelPrint\"");
        _server  = new Row("Server");
        _queue   = new Row("Wachtrij");
        _version = new Row("Versie");
        foreach (var r in new[] { _account, _allowed, _printer, _server, _queue, _version })
        {
            list.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
            list.Controls.Add(r);
        }

        // --- footer ---------------------------------------------------------------------------
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 68, BackColor = Color.FromArgb(249, 250, 251) };
        var how = new Label
        {
            Text = "Afdrukken: kies de printer \"LevelPrint\" en badge daarna aan een printer van de school.",
            ForeColor = Gray, AutoSize = false, Size = new Size(468, 34), Location = new Point(16, 6),
            Font = new Font("Segoe UI", 8.5f),
        };
        var web = new LinkLabel { Text = "LevelPrint openen in de browser", AutoSize = true, Location = new Point(16, 40), LinkColor = Blue };
        web.LinkClicked += (_, _) => _app.OpenServer();
        footer.Controls.AddRange(new Control[] { how, web });

        Controls.Add(list);
        Controls.Add(footer);
        Controls.Add(header);

        // --- actions --------------------------------------------------------------------------
        _account.Button.Click += async (_, _) =>
        {
            _account.Button.Enabled = false;
            try { if (_app.SignedIn) await _app.SignOutAsync(); else await _app.SignInAsync(); }
            finally { _account.Button.Enabled = true; }
        };
        _allowed.Button.Click += async (_, _) => await _app.RefreshStatusAsync();
        _printer.Button.Click += (_, _) => _app.SetUpPrinter(ask: false);
        _server.Button.Click += async (_, _) => await _app.RefreshStatusAsync();
        _queue.Button.Click += async (_, _) => await _app.ProcessQueueAsync();
        _version.Button.Click += async (_, _) =>
        {
            if (_app.NewVersion is not null) _app.InstallUpdate();
            else await _app.CheckForUpdatesAsync();
        };

        _app.StateChanged += OnState;
        FormClosed += (_, _) => _app.StateChanged -= OnState;
        Shown += async (_, _) => { Render(); await _app.CheckForUpdatesAsync(); };
        Render();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;                                       // keep running in the tray
            Hide();
            if (!_hintShown)
            {
                _hintShown = true;
                _app.Balloon("LevelPrint", "LevelPrint blijft actief rechtsonder in het systeemvak.", ToolTipIcon.Info);
            }
            return;
        }
        base.OnFormClosing(e);
    }

    private void OnState()
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(Render); else Render();
    }

    private void Render()
    {
        var a = _app;
        if (!a.Configured)
        {
            _account.Set(Red, "Niet ingesteld", "De server/tenant ontbreekt in de installatie.", null);
        }
        else if (a.SignedIn)
        {
            _account.Set(Green, a.Display ?? a.Username ?? "Aangemeld", a.Username ?? "", "Afmelden");
        }
        else
        {
            _account.Set(Orange, "Niet aangemeld", "Eén keer aanmelden met je schoolaccount.", "Aanmelden");
        }

        if (!a.SignedIn) _allowed.Set(Gray, "Onbekend", "Meld je eerst aan.", null);
        else if (a.Allowed == true) _allowed.Set(Green, "Ja, printen is toegestaan", "Je afdrukken gaan naar je wachtrij op de server.", "Vernieuwen");
        else if (a.Allowed == false) _allowed.Set(Red, "Nee, printen staat uit", "Vraag je beheerder om printen via laptop aan te zetten.", "Vernieuwen");
        else _allowed.Set(Gray, "Onbekend", "De server is niet bereikbaar.", "Vernieuwen");

        if (a.PrinterInstalled) _printer.Set(Green, "Klaar", "Kies \"LevelPrint\" in het afdrukvenster.", null);
        else _printer.Set(Red, "Niet ingesteld", "De printer ontbreekt op deze laptop.", "Instellen");

        var host = a.ServerHost;
        if (a.ServerReachable == true)
            _server.Set(Green, "Verbonden", $"{host} · laatst contact {a.LastContact:HH:mm:ss}", "Vernieuwen");
        else if (a.ServerReachable == false)
            _server.Set(Red, "Niet bereikbaar", $"{host} · afdrukken wachten tot er weer verbinding is", "Opnieuw");
        else
            _server.Set(Gray, "Bezig…", host, null);

        if (a.Queue == 0) _queue.Set(Green, "Leeg", "Alle afdrukken zijn verstuurd.", null);
        else _queue.Set(Orange, $"{a.Queue} afdruk(ken) wachten", a.SignedIn ? "Worden automatisch verstuurd." : "Meld je aan om ze te versturen.", "Nu versturen");

        var ver = $"Versie {DeviceInfo.ClientVersion}";
        if (PackageInfo.IsPackaged)
            _version.Set(Green, ver, "Updates komen via de Microsoft Store.", null);
        else if (a.NewVersion is not null)
            _version.Set(Orange, ver, a.UpdateText ?? $"Nieuwe versie {a.NewVersion} beschikbaar", $"Bijwerken");
        else
            _version.Set(a.UpdateText == "Je hebt de nieuwste versie" ? Green : Gray, ver,
                a.UpdateText ?? "Updates worden automatisch geïnstalleerd.", "Zoek naar updates");
    }

    /// <summary>One status line: colored dot, title, detail text and an optional action button.</summary>
    private sealed class Row : Panel
    {
        private readonly Label _dot, _value, _detail;
        public Button Button { get; }

        public Row(string caption)
        {
            Dock = DockStyle.Fill;
            Margin = new Padding(0);
            Paint += (_, e) => e.Graphics.DrawLine(new Pen(Line), 0, Height - 1, Width, Height - 1);

            _dot = new Label { Text = "●", AutoSize = true, Location = new Point(0, 12), Font = new Font("Segoe UI", 11f) };
            var cap = new Label { Text = caption, AutoSize = true, Location = new Point(22, 4), ForeColor = Gray, Font = new Font("Segoe UI", 8.5f) };
            _value = new Label { AutoSize = true, Location = new Point(22, 21), Font = new Font("Segoe UI Semibold", 10.5f) };
            _detail = new Label { AutoSize = false, Location = new Point(22, 44), Size = new Size(300, 18), ForeColor = Gray, Font = new Font("Segoe UI", 8.5f), AutoEllipsis = true };
            Button = new Button { Size = new Size(128, 30), FlatStyle = FlatStyle.System };
            Controls.AddRange(new Control[] { _dot, cap, _value, _detail, Button });
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            // Button on the right, detail text fills the rest (the row only knows its width once docked).
            Button.Location = new Point(Width - Button.Width - 2, (Height - Button.Height) / 2);
            _detail.Width = Math.Max(80, Width - 22 - (Button.Visible ? Button.Width + 12 : 4));
        }

        public void Set(Color color, string value, string detail, string? button)
        {
            _dot.ForeColor = color;
            _value.Text = value;
            _detail.Text = detail;
            Button.Visible = button is not null;
            if (button is not null) Button.Text = button;
            PerformLayout();
        }
    }
}
