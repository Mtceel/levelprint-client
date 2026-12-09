using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;

namespace Stapel.Client;

/// <summary>
/// The LevelPrint window: a dashboard with my print usage this month (and budget), the jobs that are
/// waiting for me at the printer, my recent jobs, and the state of this laptop (allowed, printer,
/// server, version/updates). Everything is painted on one surface, so it looks the same on every
/// Windows version. Closing only hides it; the app keeps running in the tray to catch print jobs.
/// </summary>
public class MainForm : Form
{
    // ---- palette (Tailwind-ish) ----------------------------------------------------------------
    private static readonly Color Bg = Color.FromArgb(243, 244, 246);
    private static readonly Color CardBg = Color.White;
    private static readonly Color Border = Color.FromArgb(229, 231, 235);
    private static readonly Color Ink = Color.FromArgb(17, 24, 39);
    private static readonly Color Muted = Color.FromArgb(107, 114, 128);
    private static readonly Color Faint = Color.FromArgb(156, 163, 175);
    private static readonly Color Blue = Color.FromArgb(37, 99, 235);
    private static readonly Color Indigo = Color.FromArgb(79, 70, 229);
    private static readonly Color BlueSoft = Color.FromArgb(239, 246, 255);
    private static readonly Color Green = Color.FromArgb(22, 163, 74);
    private static readonly Color GreenSoft = Color.FromArgb(220, 252, 231);
    private static readonly Color Orange = Color.FromArgb(217, 119, 6);
    private static readonly Color OrangeSoft = Color.FromArgb(255, 247, 237);
    private static readonly Color Red = Color.FromArgb(220, 38, 38);
    private static readonly Color RedSoft = Color.FromArgb(254, 226, 226);
    private static readonly Color Track = Color.FromArgb(229, 231, 235);

    private static readonly CultureInfo Nl = CultureInfo.GetCultureInfo("nl-BE");

    // ---- fonts (points, so they follow the DPI on their own) -------------------------------------
    private readonly Font _fHello = new("Segoe UI Semibold", 16f);
    private readonly Font _fTitle = new("Segoe UI Semibold", 10.5f);
    private readonly Font _fBody = new("Segoe UI", 9.5f);
    private readonly Font _fBodyBold = new("Segoe UI Semibold", 9.5f);
    private readonly Font _fSmall = new("Segoe UI", 8.5f);
    private readonly Font _fSmallBold = new("Segoe UI Semibold", 8.5f);
    private readonly Font _fTiny = new("Segoe UI Semibold", 7f);
    private readonly Font _fBig = new("Segoe UI Semibold", 22f);
    private readonly Font _fLabel = new("Segoe UI Semibold", 8f);

    private readonly TrayApp _app;
    private readonly Image _logo;
    private readonly System.Windows.Forms.Timer _clock;
    private readonly List<Hot> _hots = new();
    private string? _hover;
    private bool _busy;
    private static bool _hintShown;

    private const int W = 880, H = 660;          // logical (96 dpi) client size

    private sealed record Hot(string Id, Rectangle Rect, Action Click);

    public MainForm(TrayApp app)
    {
        _app = app;
        Text = "LevelPrint";
        Icon = TrayApp.LoadAppIcon();
        _logo = Icon.ToBitmap();
        AutoScaleMode = AutoScaleMode.None;         // we scale ourselves (S())
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Bg;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        ClientSize = new Size(S(W), S(H));

        _clock = new System.Windows.Forms.Timer { Interval = 30_000 };
        _clock.Tick += (_, _) => Invalidate();       // "12 min geleden", "nog 3 u" keep moving
        _clock.Start();

        _app.StateChanged += OnState;
        FormClosed += (_, _) => { _app.StateChanged -= OnState; _clock.Dispose(); };
        Shown += async (_, _) =>
        {
            // Fresh numbers whenever the window opens (the background refresh runs once a minute).
            if (_app.OverviewTime is null || DateTime.Now - _app.OverviewTime > TimeSpan.FromSeconds(20))
                await _app.RefreshStatusAsync();
            await _app.CheckForUpdatesAsync();
        };
        VisibleChanged += async (_, _) =>
        {
            if (Visible && _app.OverviewTime is { } t && DateTime.Now - t > TimeSpan.FromSeconds(20))
                await _app.RefreshStatusAsync();
        };
    }

    private int S(float v) => (int)Math.Round(v * DeviceDpi / 96f);
    private Rectangle R(float x, float y, float w, float h) => new(S(x), S(y), S(w), S(h));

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
        if (InvokeRequired) BeginInvoke(Invalidate); else Invalidate();
    }

    // =============================================================================================
    //  Painting
    // =============================================================================================

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        _hots.Clear();

        var a = _app;
        var ov = a.Overview is { IsUnsupported: false } o ? o : null;

        PaintHeader(g, a);

        if (!a.Configured)
        {
            EmptyCard(g, R(20, 116, 560, 524), "LevelPrint is niet ingesteld",
                "De server of tenant ontbreekt in de installatie. Vraag je ICT-beheerder om LevelPrint opnieuw te installeren.", null, null);
        }
        else if (!a.SignedIn)
        {
            EmptyCard(g, R(20, 116, 560, 524), "Meld je aan om te beginnen",
                "Meld je één keer aan met je Microsoft-schoolaccount. Daarna zie je hier welke afdrukken op je wachten, hoeveel je deze maand al afdrukte en je budget.",
                "Aanmelden met Microsoft", SignInOut);
        }
        else
        {
            PaintStats(g, a, ov);
            PaintHeld(g, a, ov);
            PaintRecent(g, a, ov);
        }

        PaintLaptop(g, a);
        PaintHowTo(g, a);
    }

    private void PaintHeader(Graphics g, TrayApp a)
    {
        var rect = new Rectangle(0, 0, ClientSize.Width, S(96));
        using (var br = new LinearGradientBrush(rect, Blue, Indigo, LinearGradientMode.Horizontal))
            g.FillRectangle(br, rect);
        // soft decorative circles
        using (var b = new SolidBrush(Color.FromArgb(18, 255, 255, 255)))
        {
            g.FillEllipse(b, R(640, -60, 200, 200));
            g.FillEllipse(b, R(760, 20, 160, 160));
        }

        // logo tile
        using (var b = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
            FillRound(g, b, R(22, 22, 52, 52), S(14));
        g.DrawImage(_logo, R(30, 30, 36, 36));

        var first = FirstName(a.Display);
        var hello = !a.SignedIn ? "Welkom bij LevelPrint" : $"{Greeting()}{(first is null ? "" : ", " + first)}";
        Text_(g, hello, _fHello, Color.White, S(88), S(18));

        // status pill
        var (dot, text) = Overall(a);
        var tw = Measure(g, text, _fSmallBold).Width;
        var pill = new Rectangle(S(90), S(56), S(26) + tw, S(24));
        using (var b = new SolidBrush(Color.FromArgb(46, 255, 255, 255))) FillRound(g, b, pill, pill.Height / 2);
        using (var b = new SolidBrush(dot)) g.FillEllipse(b, new Rectangle(pill.X + S(9), pill.Y + S(8), S(8), S(8)));
        using (var b = new SolidBrush(Color.FromArgb(70, dot))) g.FillEllipse(b, new Rectangle(pill.X + S(6), pill.Y + S(5), S(14), S(14)));
        Text_(g, text, _fSmallBold, Color.White, pill.X + S(22), pill.Y + S(4));

        // account on the right
        if (a.Configured)
        {
            var btnText = a.SignedIn ? "Afmelden" : "Aanmelden";
            var bw = Measure(g, btnText, _fSmallBold).Width + S(28);
            var btn = new Rectangle(ClientSize.Width - S(24) - bw, S(32), bw, S(32));
            HeaderButton(g, "account", btn, btnText, SignInOut);
            if (a.SignedIn)
            {
                var right = btn.X - S(14);
                var name = a.Display ?? a.Username ?? "";
                var mail = a.Username ?? "";
                TextRight(g, name, _fBodyBold, Color.White, right, S(30));
                TextRight(g, mail, _fSmall, Color.FromArgb(219, 234, 254), right, S(50));
            }
        }
    }

    private void PaintStats(Graphics g, TrayApp a, MyOverview? ov)
    {
        var w = (560f - 2 * 12) / 3;
        var y = 116f;

        // 1. printed this month
        var c1 = R(20, y, w, 104);
        Card(g, c1);
        Label_(g, "AFGEDRUKT DEZE MAAND", c1.X + S(16), c1.Y + S(14));
        if (ov is null) Big(g, "—", c1.X + S(14), c1.Y + S(32), Ink);
        else
        {
            var bigW = Big(g, ov.Month.Pages.ToString("N0", Nl), c1.X + S(14), c1.Y + S(32), Ink);
            Text_(g, ov.Month.Pages == 1 ? "pagina" : "pagina's", _fSmall, Muted, c1.X + S(18) + bigW, c1.Y + S(50));
            var sub = $"{ov.Month.Jobs} opdracht{(ov.Month.Jobs == 1 ? "" : "en")}" +
                      (ov.Month.ColorPages > 0 ? $" · {ov.Month.ColorPages} in kleur" : "");
            Text_(g, sub, _fSmall, Muted, c1.X + S(16), c1.Y + S(76));
        }

        // 2. spent / budget
        var c2 = R(20 + w + 12, y, w, 104);
        Card(g, c2);
        Label_(g, "VERBRUIK DEZE MAAND", c2.X + S(16), c2.Y + S(14));
        if (ov is null) Big(g, "—", c2.X + S(14), c2.Y + S(32), Ink);
        else
        {
            Big(g, Money(ov.Month.Spent), c2.X + S(14), c2.Y + S(32), Ink);
            if (ov.Budget is { } budget && budget > 0)
            {
                var pct = (float)Math.Clamp(ov.Month.Spent / budget, 0m, 1m);
                var col = pct >= 1f ? Red : pct >= 0.8f ? Orange : Green;
                var bar = new Rectangle(c2.X + S(16), c2.Y + S(74), c2.Width - S(32), S(6));
                using (var b = new SolidBrush(Track)) FillRound(g, b, bar, bar.Height / 2);
                if (pct > 0)
                    using (var b = new SolidBrush(col))
                        FillRound(g, b, new Rectangle(bar.X, bar.Y, Math.Max(bar.Height, (int)(bar.Width * pct)), bar.Height), bar.Height / 2);
                var left = budget - ov.Month.Spent;
                var t = left > 0 ? $"van {Money(budget)} · nog {Money(left)}" : $"budget van {Money(budget)} op";
                Text_(g, t, _fSmall, left > 0 ? Muted : Red, c2.X + S(16), c2.Y + S(82));
            }
            else
            {
                Text_(g, "Geen maandbudget ingesteld", _fSmall, Muted, c2.X + S(16), c2.Y + S(76));
            }
        }

        // 3. waiting
        var c3 = R(20 + 2 * (w + 12), y, w, 104);
        Card(g, c3);
        Label_(g, "WACHT OP JOU", c3.X + S(16), c3.Y + S(14));
        if (ov is null) Big(g, "—", c3.X + S(14), c3.Y + S(32), Ink);
        else
        {
            var n = ov.Held.Count;
            var bigW = Big(g, n.ToString(Nl), c3.X + S(14), c3.Y + S(32), n > 0 ? Blue : Ink);
            Text_(g, n == 1 ? "afdruk" : "afdrukken", _fSmall, Muted, c3.X + S(18) + bigW, c3.Y + S(50));
            var soon = ov.Held.Where(h => h.ExpiresUtc is not null).Select(h => h.ExpiresUtc!.Value).DefaultIfEmpty().Min();
            var sub = n == 0 ? "Niets in de wachtrij"
                    : soon != default ? $"Eerste vervalt {Remaining(soon)}" : "Badge aan een printer";
            Text_(g, sub, _fSmall, n > 0 && soon != default && soon - DateTime.UtcNow < TimeSpan.FromHours(6) ? Orange : Muted,
                c3.X + S(16), c3.Y + S(76));
        }
    }

    private void PaintHeld(Graphics g, TrayApp a, MyOverview? ov)
    {
        var card = R(20, 236, 560, 236);
        Card(g, card);
        Text_(g, "Wacht op afdrukken", _fTitle, Ink, card.X + S(18), card.Y + S(14));
        if (ov is not null && ov.Held.Count > 0)
            Badge(g, ov.Held.Count.ToString(Nl), card.X + S(18) + Measure(g, "Wacht op afdrukken", _fTitle).Width + S(6), card.Y + S(16), BlueSoft, Blue);
        if (a.OverviewTime is { } t)
            TextRight(g, $"bijgewerkt {t:HH:mm}", _fSmall, Faint, card.Right - S(18), card.Y + S(17));

        var y = card.Y + S(46);
        var inner = card.Width - S(36);

        // Local queue (not yet sent to the server) comes first: it needs attention.
        if (a.Queue > 0)
        {
            var band = new Rectangle(card.X + S(14), y, card.Width - S(28), S(44));
            using (var b = new SolidBrush(OrangeSoft)) FillRound(g, b, band, S(10));
            Glyph(g, "!", new Rectangle(band.X + S(10), band.Y + S(10), S(24), S(24)), Orange, Color.White);
            Text_(g, $"{a.Queue} afdruk{(a.Queue == 1 ? "" : "ken")} nog niet verstuurd", _fBodyBold, Ink, band.X + S(44), band.Y + S(4));
            Text_(g, a.SignedIn ? (a.ServerReachable == false ? "Geen verbinding: wordt verstuurd zodra je online bent" : "Wordt automatisch verstuurd")
                                : "Meld je aan om te versturen", _fSmall, Muted, band.X + S(44), band.Y + S(23));
            if (a.SignedIn)
            {
                var bw = Measure(g, "Nu versturen", _fSmallBold).Width + S(24);
                Button_(g, "send", new Rectangle(band.Right - S(10) - bw, band.Y + S(8), bw, S(28)), "Nu versturen", true,
                    () => _ = _app.ProcessQueueAsync());
            }
            y += S(52);
        }

        if (ov is null)
        {
            var msg = a.Overview is { IsUnsupported: true }
                ? "De server toont deze info nog niet. Na de volgende server-update verschijnen je afdrukken hier."
                : a.ServerReachable == false ? "Geen verbinding met de server. We proberen het elke minuut opnieuw."
                : "Bezig met laden…";
            Wrap(g, msg, _fBody, Muted, new Rectangle(card.X + S(18), y + S(6), inner, S(60)));
            return;
        }

        if (ov.Held.Count == 0)
        {
            var box = new Rectangle(card.X + S(18), y + S(4), inner, card.Bottom - y - S(18));
            using (var p = new Pen(Border) { DashStyle = DashStyle.Dash }) DrawRound(g, p, box, S(10));
            var cx = box.X + box.Width / 2;
            Glyph(g, "✓", new Rectangle(cx - S(16), box.Y + S(16), S(32), S(32)), GreenSoft, Green);
            TextCenter(g, "Alles is afgedrukt", _fBodyBold, Ink, cx, box.Y + S(54));
            TextCenter(g, "Druk af naar de printer \"LevelPrint\", dan verschijnt je document hier.", _fSmall, Muted, cx, box.Y + S(74));
            return;
        }

        var rowH = S(50);
        var room = (card.Bottom - S(10) - y) / rowH;
        var show = ov.Held.Count > room ? Math.Max(1, room - 1) : ov.Held.Count;
        for (var i = 0; i < show; i++)
        {
            var j = ov.Held[i];
            var row = new Rectangle(card.X + S(10), y, card.Width - S(20), rowH);
            if (i > 0) using (var p = new Pen(Color.FromArgb(243, 244, 246))) g.DrawLine(p, row.X + S(56), row.Y, row.Right - S(8), row.Y);

            FileBadge(g, j.Name, new Rectangle(row.X + S(8), row.Y + S(9), S(32), S(32)));

            var right = row.Right - S(8);
            var est = j.Estimate > 0 ? "≈ " + Money(j.Estimate) : "";
            var exp = j.ExpiresUtc is { } x ? "vervalt " + Remaining(x) : "";
            var rw = Math.Max(Measure(g, est, _fBodyBold).Width, Measure(g, exp, _fSmall).Width);
            TextRight(g, est, _fBodyBold, Ink, right, row.Y + S(7));
            var soon = j.ExpiresUtc is { } x2 && x2 - DateTime.UtcNow < TimeSpan.FromHours(6);
            TextRight(g, exp, _fSmall, soon ? Orange : Muted, right, row.Y + S(27));

            var textW = row.Width - S(56) - rw - S(20);
            Ellipsis(g, CleanName(j.Name), _fBodyBold, Ink, new Rectangle(row.X + S(52), row.Y + S(6), textW, S(20)));
            Ellipsis(g, HeldMeta(j), _fSmall, Muted, new Rectangle(row.X + S(52), row.Y + S(26), textW, S(18)));
            y += rowH;
        }
        if (show < ov.Held.Count)
        {
            var more = $"+ {ov.Held.Count - show} meer bekijken in de browser";
            Link(g, "more", more, card.X + S(62), y + S(8), _app.OpenServer);
        }
    }

    private void PaintRecent(Graphics g, TrayApp a, MyOverview? ov)
    {
        var card = R(20, 488, 560, 152);
        Card(g, card);
        Text_(g, "Recent", _fTitle, Ink, card.X + S(18), card.Y + S(14));
        if (ov is not null && ov.Total.Pages > 0)
            TextRight(g, $"in totaal {ov.Total.Pages.ToString("N0", Nl)} pagina's afgedrukt", _fSmall, Faint, card.Right - S(18), card.Y + S(17));

        var y = card.Y + S(44);
        if (ov is null || ov.Recent.Count == 0)
        {
            Text_(g, ov is null ? "—" : "Nog geen afdrukken.", _fBody, Muted, card.X + S(18), y + S(4));
            return;
        }
        var rowH = S(33);
        foreach (var j in ov.Recent.Take(3))
        {
            var (glyph, fg, bg) = j.Status switch
            {
                "Printed" => ("✓", Green, GreenSoft),
                "Expired" => ("⏱", Muted, Track),
                "Cancelled" => ("✕", Muted, Track),
                "Failed" => ("!", Red, RedSoft),
                _ => ("…", Blue, BlueSoft),
            };
            Glyph(g, glyph, new Rectangle(card.X + S(18), y + S(5), S(22), S(22)), bg, fg);
            var status = j.Status switch
            {
                "Printed" => j.Printer is { Length: > 0 } p ? p : "Afgedrukt",
                "Expired" => "Verlopen, niet afgehaald",
                "Cancelled" => "Geannuleerd",
                "Failed" => "Mislukt",
                _ => "Bezig…",
            };
            var meta = $"{status} · {When(j.WhenUtc)}" + (j.Pages > 0 ? $" · {j.Pages} p." : "");
            var cost = j.Cost is { } c && c != 0 ? Money(c) : "";
            TextRight(g, cost, _fBodyBold, Ink, card.Right - S(18), y + S(6));
            var nameW = S(230);                                  // fixed columns: name | meta | cost
            Ellipsis(g, CleanName(j.Name), _fBodyBold, Ink, new Rectangle(card.X + S(50), y + S(6), nameW, S(20)));
            Ellipsis(g, meta, _fSmall, Muted, new Rectangle(card.X + S(290), y + S(8), card.Width - S(290) - S(90), S(18)));
            y += rowH;
        }
    }

    private void PaintLaptop(Graphics g, TrayApp a)
    {
        var card = R(596, 116, 264, 312);
        Card(g, card);
        Text_(g, "Deze laptop", _fTitle, Ink, card.X + S(18), card.Y + S(14));

        var y = card.Y + S(48);
        void Row(string id, Color dot, string title, string detail, string? action, Action? click)
        {
            using (var b = new SolidBrush(Color.FromArgb(40, dot))) g.FillEllipse(b, new Rectangle(card.X + S(16), y + S(2), S(16), S(16)));
            using (var b = new SolidBrush(dot)) g.FillEllipse(b, new Rectangle(card.X + S(20), y + S(6), S(8), S(8)));
            var aw = action is null ? 0 : Measure(g, action, _fSmallBold).Width + S(6);
            Ellipsis(g, title, _fBodyBold, Ink, new Rectangle(card.X + S(40), y - S(1), card.Width - S(56) - aw, S(20)));
            Wrap(g, detail, _fSmall, Muted, new Rectangle(card.X + S(40), y + S(19), card.Width - S(56), S(34)));
            if (action is not null && click is not null)
                LinkRight(g, id, action, card.Right - S(16), y, click);
            y += S(64);
        }

        if (!a.SignedIn) Row("allowed", Faint, "Printen", "Meld je aan om te zien of je mag printen.", null, null);
        else if (a.Allowed == true) Row("allowed", Green, "Printen toegestaan", "Afdrukken gaan naar je wachtrij op de server.", "Vernieuwen", () => _ = _app.RefreshStatusAsync());
        else if (a.Allowed == false) Row("allowed", Red, "Printen staat uit", "Vraag je beheerder om printen via laptop aan te zetten.", "Vernieuwen", () => _ = _app.RefreshStatusAsync());
        else if (a.ServerReachable == true) Row("allowed", Orange, "Aanmelding niet aanvaard", "De server herkent je aanmelding niet. Meld opnieuw aan.", "Aanmelden", () => _ = _app.SignInAsync());
        else Row("allowed", Faint, "Printen: onbekend", "De server is niet bereikbaar.", "Opnieuw", () => _ = _app.RefreshStatusAsync());

        if (a.PrinterInstalled) Row("printer", Green, "Printer \"LevelPrint\"", "Klaar. Kies ze in het afdrukvenster.", null, null);
        else Row("printer", Red, "Printer ontbreekt", "De printer \"LevelPrint\" staat niet op deze laptop.", "Instellen", () => _app.SetUpPrinter(ask: false));

        if (a.ServerReachable == true) Row("server", Green, "Verbonden", $"{a.ServerHost} · {a.LastContact:HH:mm}", null, null);
        else if (a.ServerReachable == false) Row("server", Red, "Geen verbinding", $"{a.ServerHost} · afdrukken wachten op de laptop", "Opnieuw", () => _ = _app.RefreshStatusAsync());
        else Row("server", Faint, "Verbinden…", a.ServerHost, null, null);

        var ver = $"Versie {DeviceInfo.ClientVersion}";
        if (PackageInfo.IsPackaged) Row("version", Green, ver, "Updates komen via de Microsoft Store.", null, null);
        else if (a.UpdateBusy) Row("version", Blue, $"Bijwerken naar {a.NewVersion}…", a.UpdateText ?? "Bezig…", null, null);
        else if (a.NewVersion is not null) Row("version", Orange, ver, a.UpdateText ?? $"Versie {a.NewVersion} is beschikbaar", "Bijwerken", _app.InstallUpdate);
        else Row("version", a.UpdateText == "Je hebt de nieuwste versie" ? Green : Faint, ver,
            a.UpdateText ?? "Updates worden automatisch geïnstalleerd.", "Controleren", () => _ = _app.CheckForUpdatesAsync());
    }

    private void PaintHowTo(Graphics g, TrayApp a)
    {
        var card = R(596, 444, 264, 196);
        Card(g, card);
        Text_(g, "Zo print je", _fTitle, Ink, card.X + S(18), card.Y + S(14));
        var steps = new[]
        {
            "Kies de printer \"LevelPrint\" bij Afdrukken.",
            "Je document staat hier bij \"Wacht op afdrukken\".",
            "Badge aan een printer en geef het vrij.",
        };
        var y = card.Y + S(46);
        for (var i = 0; i < steps.Length; i++)
        {
            var c = new Rectangle(card.X + S(18), y, S(22), S(22));
            using (var b = new SolidBrush(BlueSoft)) g.FillEllipse(b, c);
            TextCenter(g, (i + 1).ToString(), _fSmallBold, Blue, c.X + c.Width / 2, c.Y + S(3));
            Wrap(g, steps[i], _fSmall, Ink, new Rectangle(card.X + S(48), y + S(2), card.Width - S(64), S(34)));
            y += S(38);
        }
        Link(g, "web", "LevelPrint openen in de browser ↗", card.X + S(18), card.Bottom - S(32), _app.OpenServer);
    }

    // =============================================================================================
    //  Actions & mouse
    // =============================================================================================

    private async void SignInOut()
    {
        if (_busy) return;
        _busy = true; Invalidate();
        try { if (_app.SignedIn) await _app.SignOutAsync(); else await _app.SignInAsync(); }
        finally { _busy = false; Invalidate(); }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hot = _hots.LastOrDefault(h => h.Rect.Contains(e.Location));
        Cursor = hot is null ? Cursors.Default : Cursors.Hand;
        if (hot?.Id != _hover) { _hover = hot?.Id; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover is not null) { _hover = null; Invalidate(); }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        _hots.LastOrDefault(h => h.Rect.Contains(e.Location))?.Click();
    }

    // =============================================================================================
    //  Drawing helpers
    // =============================================================================================

    private void Card(Graphics g, Rectangle r)
    {
        // faint shadow + white rounded card
        using (var sh = new SolidBrush(Color.FromArgb(10, 0, 0, 0)))
            FillRound(g, sh, new Rectangle(r.X, r.Y + S(2), r.Width, r.Height), S(14));
        using (var b = new SolidBrush(CardBg)) FillRound(g, b, r, S(14));
        using (var p = new Pen(Border)) DrawRound(g, p, r, S(14));
    }

    private void EmptyCard(Graphics g, Rectangle r, string title, string text, string? button, Action? click)
    {
        Card(g, r);
        var cx = r.X + r.Width / 2;
        var tile = new Rectangle(cx - S(36), r.Y + S(110), S(72), S(72));
        using (var b = new SolidBrush(BlueSoft)) FillRound(g, b, tile, S(20));
        g.DrawImage(_logo, new Rectangle(tile.X + S(16), tile.Y + S(16), S(40), S(40)));
        TextCenter(g, title, _fHello, Ink, cx, tile.Bottom + S(22));
        var tr = new Rectangle(r.X + S(70), tile.Bottom + S(62), r.Width - S(140), S(60));
        using (var sf = new StringFormat { Alignment = StringAlignment.Center })
        using (var b = new SolidBrush(Muted)) g.DrawString(text, _fBody, b, tr, sf);
        if (button is not null && click is not null)
        {
            var bw = Measure(g, button, _fBodyBold).Width + S(40);
            Button_(g, "empty", new Rectangle(cx - bw / 2, tr.Bottom + S(16), bw, S(40)), _busy ? "Bezig…" : button, true, click, _fBodyBold);
        }
    }

    private void Button_(Graphics g, string id, Rectangle r, string text, bool primary, Action click, Font? font = null)
    {
        var hover = _hover == id;
        var bg = primary ? (hover ? Color.FromArgb(29, 78, 216) : Blue) : (hover ? Color.FromArgb(249, 250, 251) : Color.White);
        using (var b = new SolidBrush(bg)) FillRound(g, b, r, r.Height / 2);
        if (!primary) using (var p = new Pen(Border)) DrawRound(g, p, r, r.Height / 2);
        TextCentered(g, text, font ?? _fSmallBold, primary ? Color.White : Ink, r);
        _hots.Add(new Hot(id, r, click));
    }

    private void HeaderButton(Graphics g, string id, Rectangle r, string text, Action click)
    {
        var hover = _hover == id;
        using (var b = new SolidBrush(hover ? Color.White : Color.FromArgb(40, 255, 255, 255))) FillRound(g, b, r, r.Height / 2);
        using (var p = new Pen(Color.FromArgb(120, 255, 255, 255))) DrawRound(g, p, r, r.Height / 2);
        TextCentered(g, _busy ? "Bezig…" : text, _fSmallBold, hover ? Blue : Color.White, r);
        _hots.Add(new Hot(id, r, click));
    }

    private void Link(Graphics g, string id, string text, int x, int y, Action click)
    {
        var sz = Measure(g, text, _fSmallBold);
        var hover = _hover == id;
        using var f = hover ? new Font(_fSmallBold, FontStyle.Underline) : null;
        Text_(g, text, f ?? _fSmallBold, hover ? Indigo : Blue, x, y);
        _hots.Add(new Hot(id, new Rectangle(x - S(2), y - S(2), sz.Width + S(4), sz.Height + S(4)), click));
    }

    private void LinkRight(Graphics g, string id, string text, int right, int y, Action click) =>
        Link(g, id, text, right - Measure(g, text, _fSmallBold).Width, y, click);

    private void Badge(Graphics g, string text, int x, int y, Color bg, Color fg)
    {
        var w = Measure(g, text, _fSmallBold).Width + S(14);
        var r = new Rectangle(x, y, Math.Max(w, S(22)), S(20));
        using (var b = new SolidBrush(bg)) FillRound(g, b, r, r.Height / 2);
        TextCentered(g, text, _fSmallBold, fg, r);
    }

    private void Glyph(Graphics g, string glyph, Rectangle r, Color bg, Color fg)
    {
        using (var b = new SolidBrush(bg)) g.FillEllipse(b, r);
        using var f = new Font("Segoe UI Symbol", r.Height * 72f / DeviceDpi * 0.5f, FontStyle.Bold);
        TextCentered(g, glyph, f, fg, r);
    }

    private void FileBadge(Graphics g, string name, Rectangle r)
    {
        var ext = Ext(name);
        var (bg, fg) = ext switch
        {
            "PDF" => (RedSoft, Red),
            "DOC" => (BlueSoft, Blue),
            "XLS" => (GreenSoft, Green),
            "PPT" => (OrangeSoft, Orange),
            _ => (Color.FromArgb(243, 244, 246), Muted),
        };
        using (var b = new SolidBrush(bg)) FillRound(g, b, r, S(8));
        TextCentered(g, ext, _fTiny, fg, r);
    }

    private int Big(Graphics g, string text, int x, int y, Color c)
    {
        Text_(g, text, _fBig, c, x, y);
        return Measure(g, text, _fBig).Width;
    }

    private void Label_(Graphics g, string text, int x, int y) => Text_(g, text, _fLabel, Faint, x, y);

    private static void Text_(Graphics g, string text, Font f, Color c, int x, int y)
    {
        using var b = new SolidBrush(c);
        g.DrawString(text, f, b, x, y, StringFormat.GenericTypographic);
    }

    private static void TextRight(Graphics g, string text, Font f, Color c, int right, int y)
    {
        if (string.IsNullOrEmpty(text)) return;
        Text_(g, text, f, c, right - Measure(g, text, f).Width, y);
    }

    private static void TextCenter(Graphics g, string text, Font f, Color c, int cx, int y) =>
        Text_(g, text, f, c, cx - Measure(g, text, f).Width / 2, y);

    private static void TextCentered(Graphics g, string text, Font f, Color c, Rectangle r)
    {
        using var b = new SolidBrush(c);
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, f, b, r, sf);
    }

    private static void Ellipsis(Graphics g, string text, Font f, Color c, Rectangle r)
    {
        if (r.Width <= 0) return;
        using var b = new SolidBrush(c);
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, f, b, r, sf);
    }

    private static void Wrap(Graphics g, string text, Font f, Color c, Rectangle r)
    {
        using var b = new SolidBrush(c);
        using var sf = new StringFormat { Trimming = StringTrimming.EllipsisWord };
        g.DrawString(text, f, b, r, sf);
    }

    private static Size Measure(Graphics g, string text, Font f)
    {
        if (string.IsNullOrEmpty(text)) return Size.Empty;
        var s = g.MeasureString(text, f, int.MaxValue, StringFormat.GenericTypographic);
        return new Size((int)Math.Ceiling(s.Width), (int)Math.Ceiling(s.Height));
    }

    private static GraphicsPath RoundPath(Rectangle r, int radius)
    {
        var d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static void FillRound(Graphics g, Brush b, Rectangle r, int radius)
    {
        using var p = RoundPath(r, radius);
        g.FillPath(b, p);
    }

    private static void DrawRound(Graphics g, Pen pen, Rectangle r, int radius)
    {
        using var p = RoundPath(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), radius);
        g.DrawPath(pen, p);
    }

    // =============================================================================================
    //  Text helpers
    // =============================================================================================

    private static (Color, string) Overall(TrayApp a)
    {
        if (!a.Configured) return (Red, "Niet ingesteld");
        if (!a.SignedIn) return (Color.FromArgb(253, 186, 116), "Niet aangemeld");
        if (a.ServerReachable == false) return (Color.FromArgb(252, 165, 165), "Geen verbinding met de server");
        if (a.Allowed == false) return (Color.FromArgb(252, 165, 165), "Printen staat uit voor je account");
        if (!a.PrinterInstalled) return (Color.FromArgb(253, 186, 116), "Printer nog niet ingesteld");
        if (a.Allowed == true) return (Color.FromArgb(134, 239, 172), "Klaar om te printen");
        return (Color.FromArgb(203, 213, 225), "Verbinden…");
    }

    private static string Greeting()
    {
        var h = DateTime.Now.Hour;
        return h < 6 ? "Goeienacht" : h < 12 ? "Goeiemorgen" : h < 18 ? "Goeiemiddag" : "Goeienavond";
    }

    private static string? FirstName(string? display)
    {
        if (string.IsNullOrWhiteSpace(display)) return null;
        var d = display.Contains('@') ? display.Split('@')[0].Split('.')[0] : display.Split(' ')[0];
        return d.Length == 0 ? null : char.ToUpper(d[0], Nl) + d[1..];
    }

    private static string Money(decimal v) => "€ " + v.ToString("0.00", Nl);

    private static string HeldMeta(MyOverview.HeldJob j)
    {
        var parts = new List<string>();
        if (j.Pages is { } p and > 0) parts.Add(p == 1 ? "1 pagina" : $"{p} pagina's");
        if (j.Copies > 1) parts.Add($"{j.Copies} ex.");
        parts.Add(j.Color ? "kleur" : "z/w");
        if (j.Duplex) parts.Add("recto-verso");
        if (!string.IsNullOrEmpty(j.Paper) && j.Paper != "A4") parts.Add(j.Paper);
        parts.Add(When(j.ReceivedUtc));
        return string.Join(" · ", parts);
    }

    private static string When(DateTime utc)
    {
        var local = utc.ToLocalTime();
        var span = DateTime.Now - local;
        if (span < TimeSpan.FromMinutes(1)) return "zonet";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min geleden";
        if (local.Date == DateTime.Today) return $"vandaag {local:HH:mm}";
        if (local.Date == DateTime.Today.AddDays(-1)) return $"gisteren {local:HH:mm}";
        if (span < TimeSpan.FromDays(6)) return local.ToString("ddd HH:mm", Nl);
        return local.ToString("d MMM", Nl);
    }

    private static string Remaining(DateTime utc)
    {
        var left = utc - DateTime.UtcNow;
        if (left <= TimeSpan.Zero) return "nu";
        if (left < TimeSpan.FromHours(1)) return $"over {Math.Max(1, (int)left.TotalMinutes)} min";
        if (left < TimeSpan.FromHours(24)) return $"over {(int)left.TotalHours} u";
        return $"over {(int)left.TotalDays} d {(int)left.Hours} u";
    }

    /// <summary>"Microsoft Word - Toets.docx" → "Toets.docx".</summary>
    private static string CleanName(string name)
    {
        foreach (var prefix in new[] { "Microsoft Word - ", "Microsoft PowerPoint - ", "Microsoft Excel - " })
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return name[prefix.Length..];
        return string.IsNullOrWhiteSpace(name) ? "(zonder naam)" : name;
    }

    private static string Ext(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains(".pdf")) return "PDF";
        if (n.Contains(".doc") || n.StartsWith("microsoft word")) return "DOC";
        if (n.Contains(".xls") || n.StartsWith("microsoft excel")) return "XLS";
        if (n.Contains(".ppt") || n.StartsWith("microsoft powerpoint")) return "PPT";
        if (n.Contains(".jpg") || n.Contains(".png") || n.Contains(".jpeg")) return "IMG";
        if (n.Contains(".txt")) return "TXT";
        return "DOC";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var f in new[] { _fHello, _fTitle, _fBody, _fBodyBold, _fSmall, _fSmallBold, _fTiny, _fBig, _fLabel }) f.Dispose();
            _logo.Dispose();
        }
        base.Dispose(disposing);
    }
}
