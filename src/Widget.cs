using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace CountdownWidget;

/// <summary>
/// The widget: one fixed-size, borderless, per-pixel-transparent window. Everything is drawn by hand
/// (no child controls), so the size never changes no matter how many countdowns exist. Only the list scrolls.
/// </summary>
internal sealed class Widget : Form
{
    // ---- layout, in logical pixels (scaled by DPI at draw time) ----
    const int FloatW = 340, FloatH = 470, DockW = 360;
    int W = FloatW, H = FloatH;                       // logical size; when docked, H follows the screen height
    const int RowH = 31;
    const int NoteMinH = 214;
    const int NoteFontPx = 17;
    bool NoteVisible => docked && H >= 334 + 80 + NoteMinH + 24;   // the sticky note only fits in the tall docked strip
    // Below the hero the strip is shared: the list takes only the room its rows need (at most 60% of the space),
    // and the sticky note gets everything else, so a few countdowns leave the note large.
    float ListHeight
    {
        get
        {
            if (!NoteVisible) return Math.Max(70, H - 334 - 10);
            float room = H - 334 - 24;                         // space below the hero, minus margins
            float noteMin = Math.Max(NoteMinH, room * 0.4f);
            float wanted = Math.Max(RowH + 4, state.Events.Count * RowH + 4);
            return Math.Min(wanted, room - noteMin);
        }
    }
    RectangleF NoteRect { get { float top = 334 + ListHeight + 14; return new RectangleF(12, top, W - 24, H - 12 - top); } }
    RectangleF ListRect => new(8, 334, W - 16, ListHeight);
    RectangleF BtnHide => new(W - 38, 8, 26, 22);
    RectangleF BtnMenu => new(W - 66, 8, 26, 22);
    RectangleF BtnAdd => new(W - 94, 8, 26, 22);
    RectangleF BtnPin => new(W - 132, 8, 36, 22);
    const float ThumbHitWidth = 14;

    internal enum Kind { None, Pin, Add, Menu, Hide, Row, RowEdit, Thumb, Track, AddHero, Note }
    internal readonly record struct Hit(Kind Kind, int Index);

    // ---- state ----
    readonly string dataFile;
    readonly AppState state;
    readonly bool shotMode;
    readonly NotifyIcon tray = new();
    readonly AppBar bar = new();
    readonly NoteStore noteStore;
    string noteText = "";
    bool noteDirty;
    float noteScroll;
    NoteEditor noteEditor;
    readonly WinTimer noteSave = new() { Interval = 500 };
    bool docked;                 // currently registered as a screen-edge appbar
    Rectangle dockRect;          // the strip Windows approved, in physical pixels
    readonly ContextMenuStrip trayMenu = new(), widgetMenu = new();
    readonly WinTimer tick = new() { Interval = 250 };
    readonly WinTimer anim = new() { Interval = 15 };
    readonly WinTimer saveDebounce = new() { Interval = 600 };
    EventItem menuTarget;
    Native.Surface surface;
    Bitmap listBmp;
    float scale = 1f;
    float scrollY, scrollTarget;
    long lastRenderSecond = -1;
    Hit hover = new(Kind.None, -1);
    bool mouseInside, draggingThumb, quitting;
    float thumbGrabOffset;
    long lastWheelTick;
    readonly Dictionary<int, Font> bigFonts = new();
    Font fName, fDate, fSub, fSubLabel, fRow, fRowRight, fBtn, fLabel, fEmpty, fNote;

    public bool CanAutostart => !string.Equals(Path.GetFileName(Environment.ProcessPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase);

    public Widget(string dataDir, bool shotMode = false, AppState preset = null)
    {
        this.shotMode = shotMode;
        dataFile = Path.Combine(dataDir, "countdowns.json");
        state = preset ?? Store.Load(dataFile);
        noteStore = new NoteStore(dataDir);
        if (!shotMode) noteText = noteStore.Load();

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        TopMost = state.Settings.AlwaysOnTop;
        Text = "Countdown Widget";
        Icon = LoadIcon();

        fName = Theme.Make(Theme.Display, 23);
        fDate = Theme.Make(Theme.Sans, 13);
        fSub = Theme.Make(Theme.Display, 40);
        fSubLabel = Theme.Make(Theme.Mono, 11, true);
        fRow = Theme.Make(Theme.Sans, 14);
        fRowRight = Theme.Make(Theme.Mono, 12);
        fBtn = Theme.Make(Theme.Mono, 11, true);
        fLabel = Theme.Make(Theme.Sans, 14, true);
        fEmpty = Theme.Make(Theme.Display, 34);
        fNote = Theme.Make(Theme.Sans, NoteFontPx);

        if (shotMode) return;

        tick.Tick += (_, _) => OnTick();
        noteSave.Tick += (_, _) => { noteSave.Stop(); FlushNote(); };
        anim.Tick += (_, _) => StepScroll();
        saveDebounce.Tick += (_, _) => { saveDebounce.Stop(); if (!docked) { state.Settings.Bounds = new Bounds { X = Left, Y = Top }; SaveNow(); } };
        trayMenu.Opening += (_, _) => { menuTarget = null; Populate(trayMenu, null); };
        tray.Icon = Icon;
        tray.Text = "Countdown Widget";
        tray.ContextMenuStrip = trayMenu;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleVisible(); };
        StyleMenu(trayMenu); StyleMenu(widgetMenu);
        tray.Visible = true;
        PlaceInitially();
        tick.Start();
    }

    static Icon LoadIcon()
    {
        try { return Icon.ExtractAssociatedIcon(Environment.ProcessPath); } catch (Exception) { return SystemIcons.Application; }
    }

    // ---------------------------------------------------------------- window plumbing

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW; return cp; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        scale = Math.Max(1f, DeviceDpi / 96f);
        var env = Environment.GetEnvironmentVariable("CW_SCALE");
        if (env != null && float.TryParse(env, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s)) scale = s;
        ApplyScale();
        // Open with the selected countdown visible in the list, even with dozens of rows.
        var sorted = Sorted();
        int idx = sorted.FindIndex(x => x.Id == Current(sorted)?.Id);
        if (idx >= 0) { EnsureVisible(idx); scrollY = scrollTarget; anim.Stop(); Render(); }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        scale = e.DeviceDpiNew / 96f;
        if (docked) DockToEdge(); else ApplyScale();
    }

    void ApplyScale()
    {
        if (docked) Bounds = dockRect;
        else Size = new Size((int)Math.Round(W * scale), (int)Math.Round(H * scale));
        surface?.Dispose();
        surface = new Native.Surface(Width, Height);
        listBmp?.Dispose();
        listBmp = new Bitmap((int)Math.Ceiling(ListRect.Width * scale), (int)Math.Ceiling(ListRect.Height * scale), PixelFormat.Format32bppPArgb);
        foreach (var f in bigFonts.Values) f.Dispose();
        bigFonts.Clear();
        Render();
    }

    void PlaceInitially()
    {
        var b = state.Settings.Bounds;
        if (b != null && Screen.AllScreens.Any(s => s.WorkingArea.Contains(b.X + 40, b.Y + 40)))
        {
            Location = new Point(b.X, b.Y);
            return;
        }
        var wa = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(wa.Right - (int)(W * scale) - 16, wa.Bottom - (int)(H * scale) - 16);
    }

    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (!shotMode && Visible && !docked) { saveDebounce.Stop(); saveDebounce.Start(); }
        Render(); // keeps the layered window's reported position in sync
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Any close request (Alt+F4, taskbar, another program) just hides to the tray; only Quit or Windows shutting down really closes.
        if (!quitting && e.CloseReason != CloseReason.WindowsShutDown) { e.Cancel = true; Hide(); return; }
        base.OnFormClosing(e);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible)
        {
            lastRenderSecond = -1;
            if (state.Settings.Docked && !docked && !shotMode) DockToEdge(); else Render();
        }
        else if (docked) ReleaseDock(); // hidden widgets must not keep a strip of the screen reserved
    }

    public void ToggleVisible() { if (Visible) Hide(); else ShowWidget(); }

    public void ShowWidget()
    {
        if (!Visible) Show();
        Render();
        Activate();
    }

    public void Quit()
    {
        quitting = true;
        FlushNote();
        bar.Remove();
        SaveNow();
        tray.Visible = false;
        tray.Dispose();
        Application.Exit();
    }

    void SaveNow()
    {
        if (shotMode) return;
        try { Store.Save(dataFile, state); } catch (Exception ex) { Console.Error.WriteLine("save failed: " + ex.Message); }
    }

    // ---------------------------------------------------------------- data helpers

    List<EventItem> Sorted()
    {
        long now = TimeMath.NowMs();
        return state.Events
            .OrderBy(e => e.Target <= now ? 1 : 0)
            .ThenBy(e => e.Target <= now ? -e.Target : e.Target)
            .ToList();
    }

    EventItem Current(List<EventItem> sorted) =>
        state.Events.FirstOrDefault(e => e.Id == state.SelectedId) ?? sorted.FirstOrDefault();

    float MaxScroll(int count) => Math.Max(0, count * RowH - ListRect.Height);

    void Select(EventItem ev, bool scrollIntoView)
    {
        if (ev == null) return;
        state.SelectedId = ev.Id;
        SaveNow();
        if (scrollIntoView) EnsureVisible(Sorted().FindIndex(e => e.Id == ev.Id));
        Render();
    }

    void EnsureVisible(int index)
    {
        if (index < 0) return;
        // Keep the row clear of the soft fade at the list's top and bottom edges.
        const float margin = 20;
        float top = index * RowH, bottom = top + RowH;
        if (top < scrollTarget + margin) ScrollTo(top - margin);
        else if (bottom > scrollTarget + ListRect.Height - margin) ScrollTo(bottom - ListRect.Height + margin);
    }

    void ScrollTo(float y)
    {
        scrollTarget = Math.Clamp(y, 0, MaxScroll(state.Events.Count));
        if (shotMode) { scrollY = scrollTarget; return; }
        anim.Start();
    }

    void StepScroll()
    {
        float d = scrollTarget - scrollY;
        if (Math.Abs(d) < 0.5f) { scrollY = scrollTarget; anim.Stop(); }
        else scrollY += d * 0.35f;
        Render();
    }

    // ---------------------------------------------------------------- timing

    void OnTick()
    {
        long now = TimeMath.NowMs();
        var due = Store.TakeDue(state, now);
        if (due.Count > 0)
        {
            SaveNow();
            foreach (var ev in due) tray.ShowBalloonTip(8000, "Time's up", ev.Name, ToolTipIcon.Info);
            lastRenderSecond = -1;
        }
        if (Visible && now / 1000 != lastRenderSecond) Render();
    }

    // ---------------------------------------------------------------- drawing

    static readonly StringFormat Tf = MakeFormat(false), TfEllipsis = MakeFormat(true);
    static StringFormat MakeFormat(bool ellipsis)
    {
        var f = (StringFormat)StringFormat.GenericTypographic.Clone();
        f.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
        f.LineAlignment = StringAlignment.Near;
        if (ellipsis) f.Trimming = StringTrimming.EllipsisCharacter;
        return f;
    }

    // Soft drop shadows made of offset, translucent copies of the text. Keeps white type readable on any wallpaper.
    static readonly (float dx, float dy, int a)[] ShadowBig = { (0, 2, 70), (0, 4, 55), (1, 4, 40), (-1, 4, 40), (0, 7, 30), (2, 6, 22), (-2, 6, 22), (0, 10, 16), (3, 3, 25), (-3, 3, 25) };
    static readonly (float dx, float dy, int a)[] ShadowSmall = { (0, 1, 120), (0, 2, 80), (1, 1, 55), (-1, 1, 55), (0, 3, 40) };

    static float Measure(Graphics g, string s, Font f) => g.MeasureString(s, f, 100000, Tf).Width;

    static void Draw(Graphics g, string s, Font f, Color c, float x, float y, float maxW = 0, double alpha = 1, bool big = false)
    {
        var rect = new RectangleF(x, y, maxW > 0 ? maxW : 4000, f.Height + 6);
        var fmt = maxW > 0 ? TfEllipsis : Tf;
        foreach (var (dx, dy, a) in big ? ShadowBig : ShadowSmall)
        {
            using var sb = new SolidBrush(Color.FromArgb((int)(a * alpha), 0, 0, 0));
            g.DrawString(s, f, sb, new RectangleF(x + dx, y + dy, rect.Width, rect.Height), fmt);
        }
        using var br = new SolidBrush(Gfx.WithAlpha(c, alpha));
        g.DrawString(s, f, br, rect, fmt);
    }

    /// <summary>Letter-spaced text (GDI+ has no tracking). Returns the x where it ended.</summary>
    static float Spaced(Graphics g, string s, Font f, Color c, float x, float y, float spacing, double alpha = 1)
    {
        foreach (char ch in s)
        {
            string t = ch.ToString();
            Draw(g, t, f, c, x, y, 0, alpha);
            x += Measure(g, t, f) + spacing;
        }
        return x;
    }

    static float Ascent(Font f)
    {
        var fam = f.FontFamily; var st = f.Style;
        return f.Size * fam.GetCellAscent(st) / fam.GetEmHeight(st);
    }

    Font BigFont(float px)
    {
        int key = (int)Math.Round(px);
        if (!bigFonts.TryGetValue(key, out var f)) bigFonts[key] = f = Theme.Make(Theme.Display, key);
        return f;
    }

    void Render()
    {
        if (surface == null || !IsHandleCreated) return;
        long now = TimeMath.NowMs();
        lastRenderSecond = now / 1000;
        var sorted = Sorted();
        var cur = Current(sorted);

        using (var g = Graphics.FromImage(surface.Bmp))
        {
            Gfx.Quality(g);
            g.Clear(Color.FromArgb(1, 0, 0, 0)); // invisible, but pixels with alpha > 0 receive mouse input
            g.ScaleTransform(scale, scale);

            if (docked)
            {
                // Docked: a solid dark strip, square-edged, flush with the screen edge.
                using var panel = new SolidBrush(Color.FromArgb(255, 12, 13, 18));
                using var edgeLine = new Pen(Color.FromArgb(70, 255, 255, 255), 1f);
                g.FillRectangle(panel, 0, 0, W, H);
                g.DrawLine(edgeLine, 0.5f, 0, 0.5f, H);
            }
            else if (state.Settings.Backdrop)
            {
                // Dark enough that desktop icons and busy wallpaper behind it fade out of the way.
                using var path = Gfx.RoundRect(new RectangleF(3, 3, W - 6, H - 6), 16);
                using var br = new SolidBrush(Color.FromArgb(252, 12, 13, 18));
                using var edge = new Pen(Color.FromArgb(46, 255, 255, 255), 1f);
                g.FillPath(br, path);
                g.DrawPath(edge, path);
            }

            DrawHeader(g);
            if (cur == null) DrawEmpty(g);
            else
            {
                Color accent = Theme.Parse(cur.Color);
                DrawHero(g, cur, accent, now);
                DrawList(g, sorted, cur, now);
            }

            if (NoteVisible) DrawNote(g);
        }
        if (Visible || shotMode) surface.Push(Handle, Left, Top);
    }

    void DrawHeader(Graphics g)
    {
        double idle = mouseInside || shotMode ? 1.0 : 0.38;
        // TOP (always-on-top) toggle
        bool top = state.Settings.AlwaysOnTop;
        Chip(g, BtnPin, hover.Kind == Kind.Pin);
        Draw(g, "TOP", fBtn, top ? Theme.Amber : Theme.Dim, BtnPin.X + 6, BtnPin.Y + 4, 0, top ? Math.Max(idle, 0.7) : idle * 0.8);
        // + add
        Chip(g, BtnAdd, hover.Kind == Kind.Add);
        using (var p = new Pen(Gfx.WithAlpha(Theme.Ink, idle), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            float cx = BtnAdd.X + 13, cy = BtnAdd.Y + 11;
            g.DrawLine(p, cx - 5, cy, cx + 5, cy); g.DrawLine(p, cx, cy - 5, cx, cy + 5);
        }
        // ... menu
        Chip(g, BtnMenu, hover.Kind == Kind.Menu);
        using (var b = new SolidBrush(Gfx.WithAlpha(Theme.Ink, idle)))
        {
            float cx = BtnMenu.X + 13, cy = BtnMenu.Y + 11;
            for (int i = -1; i <= 1; i++) g.FillEllipse(b, cx + i * 6 - 1.7f, cy - 1.7f, 3.4f, 3.4f);
        }
        // - hide
        Chip(g, BtnHide, hover.Kind == Kind.Hide);
        using (var p = new Pen(Gfx.WithAlpha(Theme.Ink, idle), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            float cx = BtnHide.X + 13, cy = BtnHide.Y + 11;
            g.DrawLine(p, cx - 5, cy, cx + 5, cy);
        }
    }

    static void Chip(Graphics g, RectangleF r, bool hot)
    {
        if (!hot) return;
        using var path = Gfx.RoundRect(r, 5);
        using var br = new SolidBrush(Color.FromArgb(50, 255, 255, 255));
        g.FillPath(br, path);
    }

    void DrawEmpty(Graphics g)
    {
        Draw(g, "NO COUNTDOWNS", fEmpty, Theme.Ink, 14, 150, 312, 1, true);
        Draw(g, "Nothing is ticking yet.", fDate, Theme.Dim, 14, 196);
        var r = new RectangleF(14, 232, 150, 34);
        bool hot = hover.Kind == Kind.AddHero;
        using (var path = Gfx.RoundRect(r, 6))
        using (var br = new SolidBrush(hot ? Theme.Amber : Color.FromArgb(235, Theme.Amber)))
            g.FillPath(br, path);
        using var dark = new SolidBrush(Color.FromArgb(255, 18, 16, 10));
        g.DrawString("ADD AN EVENT", fBtn, dark, new RectangleF(r.X + 14, r.Y + 9, 130, 20), Tf);
    }

    void DrawHero(Graphics g, EventItem ev, Color accent, long now)
    {
        Draw(g, ev.Name.ToUpperInvariant(), fName, accent, 14, 36, 312);
        Draw(g, TimeMath.FormatTarget(ev.Target), fDate, Theme.Dim, 14, 67);

        long left = ev.Target - now;
        var parts = TimeMath.Breakdown(left);
        string big, unit;
        var sub = new List<(string num, string label)>();
        if (parts.Done) { big = "DONE"; unit = "ENDED " + TimeMath.Ago(-left).ToUpperInvariant(); }
        else if (parts.Days > 0)
        {
            big = parts.Days.ToString(); unit = parts.Days == 1 ? "DAY" : "DAYS";
            sub.Add((parts.Hours.ToString("00"), "HRS")); sub.Add((parts.Minutes.ToString("00"), "MIN")); sub.Add((parts.Seconds.ToString("00"), "SEC"));
        }
        else if (parts.Hours > 0)
        {
            big = parts.Hours.ToString(); unit = parts.Hours == 1 ? "HOUR" : "HOURS";
            sub.Add((parts.Minutes.ToString("00"), "MIN")); sub.Add((parts.Seconds.ToString("00"), "SEC"));
        }
        else if (parts.Minutes > 0)
        {
            big = parts.Minutes.ToString(); unit = parts.Minutes == 1 ? "MINUTE" : "MINUTES";
            sub.Add((parts.Seconds.ToString("00"), "SEC"));
        }
        else { big = parts.Seconds.ToString(); unit = parts.Seconds == 1 ? "SECOND" : "SECONDS"; }

        // Giant number: 170px, shrunk only if it would not fit the width ("DONE" is a word, so it is kept smaller).
        float size = parts.Done ? 112 : 170;
        var f = BigFont(size);
        float w = Measure(g, big, f);
        if (w > 306) f = BigFont(size * 306 / w);
        const float baseline = 218;
        Draw(g, big, f, Theme.Ink, 9, baseline - Ascent(f), 0, 1, true);

        Spaced(g, unit, fLabel, accent, 14, baseline + 8, 5);

        float x = 14;
        foreach (var (num, label) in sub)
        {
            Draw(g, num, fSub, Theme.Ink, x, 268, 0, 1, true);
            x += Measure(g, num, fSub) + 3;
            x = Spaced(g, label, fSubLabel, Theme.Dim, x, 288, 2.5f) + 12;
        }

        // hairline progress
        double p = parts.Done ? 1 : TimeMath.Progress(ev.CreatedAt, ev.Target, now);
        using (var track = new SolidBrush(Color.FromArgb(70, 255, 255, 255)))
            g.FillRectangle(track, 14, 322, 312, 2);
        using (var fill = new SolidBrush(accent))
            g.FillRectangle(fill, 14, 322, (float)(312 * p), 2);
    }

    void DrawList(Graphics g, List<EventItem> sorted, EventItem cur, long now)
    {
        int n = sorted.Count;
        float max = MaxScroll(n);
        scrollY = Math.Clamp(scrollY, 0, max);
        scrollTarget = Math.Clamp(scrollTarget, 0, max);

        int lbw = (int)Math.Ceiling(ListRect.Width * scale), lbh = (int)Math.Ceiling(ListRect.Height * scale);
        if (listBmp == null || listBmp.Width != lbw || listBmp.Height != lbh)
        {
            listBmp?.Dispose();
            listBmp = new Bitmap(lbw, lbh, PixelFormat.Format32bppPArgb);
        }
        using (var gl = Graphics.FromImage(listBmp))
        {
            Gfx.Quality(gl);
            gl.Clear(Color.Transparent);
            gl.ScaleTransform(scale, scale);
            float rowW = ListRect.Width - 12;
            for (int i = 0; i < n; i++)
            {
                float y = i * RowH - scrollY;
                if (y + RowH < 0 || y > ListRect.Height) continue;
                var ev = sorted[i];
                bool past = ev.Target <= now, isCur = ev.Id == cur.Id, hot = hover.Index == i && (hover.Kind == Kind.Row || hover.Kind == Kind.RowEdit);
                double a = past ? 0.5 : 1.0;
                if (hot)
                {
                    using var path = Gfx.RoundRect(new RectangleF(0, y + 1, rowW, RowH - 2), 6);
                    using var br = new SolidBrush(Color.FromArgb(34, 255, 255, 255));
                    gl.FillPath(br, path);
                }
                Color tagColor = Theme.Parse(ev.Color);
                if (isCur)
                {
                    using var tri = new SolidBrush(Theme.Amber);
                    gl.FillPolygon(tri, new[] { new PointF(5, y + RowH / 2f - 4), new PointF(5, y + RowH / 2f + 4), new PointF(10, y + RowH / 2f) });
                }
                using (var tag = new SolidBrush(Gfx.WithAlpha(tagColor, a)))
                    gl.FillRectangle(tag, 16, y + 8, 3, RowH - 16);

                string name = ev.Name.ToUpperInvariant();
                Draw(gl, name, fRow, isCur ? Theme.Ink : Theme.Dim, 27, y + 6, rowW - 27 - 78, a);

                if (hot)
                {
                    var er = new RectangleF(rowW - 44, y + 6, 40, 19);
                    using var path = Gfx.RoundRect(er, 4);
                    using var br = new SolidBrush(Color.FromArgb(hover.Kind == Kind.RowEdit ? 90 : 55, 255, 255, 255));
                    gl.FillPath(br, path);
                    Draw(gl, "EDIT", fBtn, Theme.Ink, er.X + 6, er.Y + 3, 0, 1);
                }
                else
                {
                    string r = past ? TimeMath.Ago(now - ev.Target) : TimeMath.Short(ev.Target - now);
                    float tw = Measure(gl, r, fRowRight);
                    Draw(gl, r, fRowRight, Theme.Dim, rowW - tw - 2, y + 8, 0, a);
                }
            }
        }

        // Fade the list into the desktop where more rows are hidden, so it blends instead of hard-clipping.
        int fade = (int)(22 * scale);
        if (scrollY > 1) FadeRows(listBmp, 0, fade, true);
        if (scrollY < max - 1) FadeRows(listBmp, listBmp.Height - fade, fade, false);
        g.ResetTransform();
        g.DrawImageUnscaled(listBmp, (int)Math.Round(ListRect.X * scale), (int)Math.Round(ListRect.Y * scale));
        g.ScaleTransform(scale, scale);

        if (max > 0) DrawScrollbar(g, n, max);
    }

    static void FadeRows(Bitmap bmp, int y0, int rows, bool topEdge)
    {
        rows = Math.Min(rows, bmp.Height - Math.Max(y0, 0));
        if (rows <= 0) return;
        var data = bmp.LockBits(new Rectangle(0, y0, bmp.Width, rows), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
        try
        {
            var buf = new byte[Math.Abs(data.Stride) * rows];
            Marshal.Copy(data.Scan0, buf, 0, buf.Length);
            for (int r = 0; r < rows; r++)
            {
                double t = (r + 0.5) / rows;                 // 0 at the far edge, 1 toward the middle
                double f = topEdge ? t : 1 - t;
                f = f * f * (3 - 2 * f);                      // smoothstep
                int rowStart = r * Math.Abs(data.Stride);
                for (int x = 0; x < bmp.Width * 4; x++) buf[rowStart + x] = (byte)(buf[rowStart + x] * f);
            }
            Marshal.Copy(buf, 0, data.Scan0, buf.Length);
        }
        finally { bmp.UnlockBits(data); }
    }

    RectangleF ThumbRect(int n, float max)
    {
        float trackTop = ListRect.Y + 4, trackH = ListRect.Height - 8;
        float h = Math.Max(26, trackH * ListRect.Height / (n * RowH));
        float y = trackTop + (max <= 0 ? 0 : scrollY / max) * (trackH - h);
        return new RectangleF(ListRect.Right - 6, y, 4, h);
    }

    void DrawScrollbar(Graphics g, int n, float max)
    {
        var t = ThumbRect(n, max);
        bool active = hover.Kind == Kind.Thumb || hover.Kind == Kind.Track || draggingThumb || (mouseInside && ListRect.Contains(PointToClient(Cursor.Position).X / scale, PointToClient(Cursor.Position).Y / scale));
        using var path = Gfx.RoundRect(new RectangleF(t.X, t.Y, 3, t.Height), 1.5f);
        using var br = new SolidBrush(Color.FromArgb(active ? 175 : 70, 255, 255, 255));
        g.FillPath(br, path);
    }

    // ---------------------------------------------------------------- mouse

    Hit HitTest(PointF p)
    {
        if (BtnPin.Contains(p)) return new Hit(Kind.Pin, -1);
        if (BtnAdd.Contains(p)) return new Hit(Kind.Add, -1);
        if (BtnMenu.Contains(p)) return new Hit(Kind.Menu, -1);
        if (BtnHide.Contains(p)) return new Hit(Kind.Hide, -1);
        if (NoteVisible && NoteRect.Contains(p)) return new Hit(Kind.Note, -1);
        if (state.Events.Count == 0)
            return new RectangleF(14, 232, 150, 34).Contains(p) ? new Hit(Kind.AddHero, -1) : new Hit(Kind.None, -1);

        int n = state.Events.Count;
        float max = MaxScroll(n);
        if (max > 0)
        {
            var t = ThumbRect(n, max);
            var hitCol = new RectangleF(ListRect.Right - ThumbHitWidth, ListRect.Y, ThumbHitWidth + 2, ListRect.Height);
            if (hitCol.Contains(p))
                return t.Y - 3 <= p.Y && p.Y <= t.Bottom + 3 ? new Hit(Kind.Thumb, -1) : new Hit(Kind.Track, -1);
        }
        if (ListRect.Contains(p))
        {
            int i = (int)((p.Y - ListRect.Y + scrollY) / RowH);
            if (i >= 0 && i < n)
            {
                float rowW = ListRect.Width - 12;
                float y = ListRect.Y + i * RowH - scrollY;
                bool onEdit = p.X >= ListRect.X + rowW - 44 && p.X <= ListRect.X + rowW - 4 && p.Y >= y + 6 && p.Y <= y + 25;
                return new Hit(onEdit ? Kind.RowEdit : Kind.Row, i);
            }
        }
        return new Hit(Kind.None, -1);
    }

    PointF Logical(Point p) => new(p.X / scale, p.Y / scale);

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); mouseInside = true; Render(); }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (draggingThumb) return;
        mouseInside = false; hover = new Hit(Kind.None, -1); Render();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        mouseInside = true;
        var p = Logical(e.Location);
        if (draggingThumb)
        {
            int n = state.Events.Count; float max = MaxScroll(n);
            float trackTop = ListRect.Y + 4, trackH = ListRect.Height - 8;
            float th = ThumbRect(n, max).Height;
            float frac = (p.Y - thumbGrabOffset - trackTop) / Math.Max(1, trackH - th);
            scrollTarget = scrollY = Math.Clamp(frac, 0, 1) * max;
            Render();
            return;
        }
        var h = HitTest(p);
        if (h != hover)
        {
            hover = h;
            Cursor = h.Kind == Kind.None ? Cursors.Default : Cursors.Hand;
            Render();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var p = Logical(e.Location);
        var h = HitTest(p);
        var sorted = Sorted();
        if (e.Button == MouseButtons.Right)
        {
            menuTarget = h.Kind is Kind.Row or Kind.RowEdit && h.Index < sorted.Count ? sorted[h.Index] : null;
            Populate(widgetMenu, menuTarget);
            widgetMenu.Show(Cursor.Position);
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        switch (h.Kind)
        {
            case Kind.Pin: SetAlwaysOnTop(!state.Settings.AlwaysOnTop); return;
            case Kind.Add: case Kind.AddHero: OpenEditor(null); return;
            case Kind.Menu: menuTarget = null; Populate(widgetMenu, null); widgetMenu.Show(PointToScreen(new Point((int)(BtnMenu.X * scale), (int)(BtnMenu.Bottom * scale)))); return;
            case Kind.Hide: Hide(); return;
            case Kind.Note: OpenNoteEditor(); return;
            case Kind.Row: Select(sorted[h.Index], false); return;
            case Kind.RowEdit: OpenEditor(sorted[h.Index]); return;
            case Kind.Thumb:
                draggingThumb = true; Capture = true;
                thumbGrabOffset = p.Y - ThumbRect(sorted.Count, MaxScroll(sorted.Count)).Y;
                return;
            case Kind.Track:
                ScrollTo(scrollTarget + (p.Y < ThumbRect(sorted.Count, MaxScroll(sorted.Count)).Y ? -1 : 1) * ListRect.Height * 0.9f);
                return;
            default:
                if (docked) return; // a docked strip is fixed to the screen edge
                // Anywhere else is a drag handle for the whole widget.
                Native.ReleaseCapture();
                Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
                return;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (draggingThumb) { draggingThumb = false; Capture = false; Render(); }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        var h = HitTest(Logical(e.Location));
        var sorted = Sorted();
        if (e.Button == MouseButtons.Left && h.Kind == Kind.Row && h.Index < sorted.Count) OpenEditor(sorted[h.Index]);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var pn = Logical(e.Location);
        if (NoteVisible && NoteRect.Contains(pn)) { ScrollNote(-e.Delta / 120f * 36); return; }
        int n = state.Events.Count;
        if (n == 0) return;
        var p = Logical(e.Location);
        if (ListRect.Contains(p) || (MaxScroll(n) > 0 && p.Y > ListRect.Y - 10))
        {
            ScrollTo(scrollTarget - e.Delta / 120f * RowH * 2);
            return;
        }
        // Wheel over the big number flips through events, throttled so it stays controllable.
        long t = Environment.TickCount64;
        if (t - lastWheelTick < 200) return;
        lastWheelTick = t;
        var sorted = Sorted();
        int i = Math.Max(0, sorted.FindIndex(x => x.Id == Current(sorted).Id));
        Select(sorted[(i + (e.Delta < 0 ? 1 : -1) + n) % n], true);
    }

    // ---------------------------------------------------------------- editing and menus

    void OpenEditor(EventItem ev)
    {
        using var dlg = new EditorForm(ev) { TopMost = TopMost };
        var result = dlg.ShowDialog(Visible ? this : null);
        long now = TimeMath.NowMs();
        if (dlg.Deleted && ev != null) Store.Delete(state, ev.Id);
        else if (result == DialogResult.OK)
        {
            var saved = Store.Upsert(state, ev?.Id, dlg.EventName, dlg.TargetMs, dlg.ColorHex, now);
            if (saved != null) { state.SelectedId = saved.Id; EnsureVisible(Sorted().FindIndex(e => e.Id == saved.Id)); }
        }
        SaveNow();
        lastRenderSecond = -1;
        Render();
    }

    // ---------------------------------------------------------------- sticky note

    static readonly StringFormat TfWrap = MakeWrapFormat();
    static StringFormat MakeWrapFormat()
    {
        var f = (StringFormat)StringFormat.GenericTypographic.Clone();
        f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        f.LineAlignment = StringAlignment.Near;
        return f; // word wrap stays on: NoWrap is deliberately not set
    }

    void NoteChanged(string text)
    {
        noteText = text;
        noteDirty = true;
        noteSave.Stop(); noteSave.Start(); // save shortly after typing pauses; also flushed on close, hide and quit
        Render();
    }

    void FlushNote()
    {
        noteSave.Stop();
        if (!noteDirty || shotMode) return;
        noteDirty = false;
        try { noteStore.Save(noteText); }
        catch (Exception ex) { noteDirty = true; Console.Error.WriteLine("note save failed: " + ex.Message); }
    }

    void ScrollNote(float delta) { noteScroll = Math.Max(0, noteScroll + delta); Render(); }

    void OpenNoteEditor()
    {
        if (noteEditor != null && !noteEditor.IsDisposed) { noteEditor.Activate(); return; }
        Rectangle bounds;
        if (NoteVisible)
        {
            var tl = PointToScreen(new Point((int)Math.Round(NoteRect.X * scale), (int)Math.Round(NoteRect.Y * scale)));
            bounds = new Rectangle(tl, new Size((int)Math.Round(NoteRect.Width * scale), (int)Math.Round(NoteRect.Height * scale)));
        }
        else
        {
            // Floating widget has no room for the note, so the editor opens as its own small note beside it.
            int w = (int)(320 * scale), h = (int)(300 * scale);
            var wa = Screen.FromHandle(Handle).WorkingArea;
            int x = Left - w - 12;
            if (x < wa.Left) x = Math.Min(Right + 12, wa.Right - w);
            bounds = new Rectangle(x, Math.Clamp(Top, wa.Top, Math.Max(wa.Top, wa.Bottom - h)), w, h);
        }
        noteEditor = new NoteEditor(noteText, NotePaper.Of(state.Settings.NoteColor), bounds, scale, NoteChanged, () =>
        {
            FlushNote();
            noteEditor = null;
            Render();
        });
        noteEditor.Show();
    }

    void DrawNote(Graphics g)
    {
        var r = NoteRect;
        Color paper = NotePaper.Of(state.Settings.NoteColor);
        for (int i = 5; i >= 1; i--) // soft drop shadow
        {
            using var sp = Gfx.RoundRect(new RectangleF(r.X - i + 2, r.Y + i * 0.9f + 2, r.Width + (i - 2) * 2, r.Height), 6);
            using var sb = new SolidBrush(Color.FromArgb(10 + (6 - i) * 5, 0, 0, 0));
            g.FillPath(sb, sp);
        }
        using var path = Gfx.RoundRect(r, 4);
        using (var pb = new SolidBrush(paper)) g.FillPath(pb, path);
        g.SetClip(path);
        using (var band = new SolidBrush(Color.FromArgb(34, 0, 0, 0))) g.FillRectangle(band, r.X, r.Y, r.Width, 16); // adhesive strip
        g.ResetClip();

        var textRect = new RectangleF(r.X + 14, r.Y + 22, r.Width - 24, r.Height - 32);
        if (string.IsNullOrEmpty(noteText))
        {
            using var hint = new SolidBrush(Color.FromArgb(120, NotePaper.Ink));
            g.DrawString("Click to write a note.\nIt saves as you type and never expires.", fNote, hint, textRect, TfWrap);
            return;
        }
        float textH = g.MeasureString(noteText, fNote, new SizeF(textRect.Width, 100000), TfWrap).Height;
        float maxScroll = Math.Max(0, textH - textRect.Height);
        noteScroll = Math.Clamp(noteScroll, 0, maxScroll);
        g.SetClip(textRect);
        using (var ink = new SolidBrush(NotePaper.Ink))
            g.DrawString(noteText, fNote, ink, new RectangleF(textRect.X, textRect.Y - noteScroll, textRect.Width, textH + 10), TfWrap);
        g.ResetClip();

        // Fade the paper over text that continues past the edge, so overflow is obvious (wheel scrolls the note).
        g.SetClip(path);
        if (noteScroll < maxScroll - 1)
        {
            var fr = new RectangleF(r.X, textRect.Bottom - 22, r.Width, 40);
            using var gb = new LinearGradientBrush(fr, Color.FromArgb(0, paper), paper, 90f);
            g.FillRectangle(gb, fr);
        }
        if (noteScroll > 1)
        {
            var fr = new RectangleF(r.X, textRect.Y - 2, r.Width, 20);
            using var gb = new LinearGradientBrush(fr, paper, Color.FromArgb(0, paper), 90f);
            g.FillRectangle(gb, fr);
        }
        g.ResetClip();
    }

    public void ShotNote(string text) { noteText = text ?? ""; noteScroll = 0; }
    public void ShotNoteScroll(float y) { noteScroll = y; }
    public void ShotNoteColor(int i) { state.Settings.NoteColor = i; }

    // ---------------------------------------------------------------- docking (screen-edge appbar)

    void SetDocked(bool on)
    {
        state.Settings.Docked = on;
        SaveNow();
        if (on) DockToEdge(); else ReleaseDock();
        Render();
    }

    /// <summary>Reserves a full-height strip on the right edge. Windows shrinks every other window's work area to fit.</summary>
    void DockToEdge()
    {
        if (!IsHandleCreated || shotMode) return;
        if (!bar.Registered && !bar.Register(Handle)) return;
        var monitor = Screen.FromHandle(Handle).Bounds;
        var rc = bar.PlaceRight(monitor, (int)Math.Round(DockW * scale));
        if (rc.Width < 100 || rc.Height < 200) return;
        dockRect = rc;
        docked = true;
        W = DockW;
        H = (int)Math.Round(rc.Height / scale);
        TopMost = true;
        ApplyScale();
    }

    /// <summary>Gives the screen space back and returns to the floating widget.</summary>
    void ReleaseDock()
    {
        bar.Remove();
        if (!docked) return;
        docked = false;
        W = FloatW; H = FloatH;
        TopMost = state.Settings.AlwaysOnTop;
        PlaceInitially();
        ApplyScale();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == AppBar.CallbackMessage)
        {
            int code = (int)m.WParam;
            if (code == AppBar.ABN_POSCHANGED && docked) BeginInvoke(new Action(DockToEdge));       // taskbar or another bar moved
            else if (code == AppBar.ABN_FULLSCREENAPP) TopMost = docked && m.LParam == IntPtr.Zero; // step aside for fullscreen apps
            return;
        }
        if (m.Msg == (int)AppBar.TaskbarCreated && docked)
        {
            // Explorer restarted: its appbar list is empty. Register again from scratch.
            BeginInvoke(new Action(() => { bar.Remove(); DockToEdge(); }));
        }
        else if (m.Msg == 0x007E /*WM_DISPLAYCHANGE*/ && docked) BeginInvoke(new Action(DockToEdge));
        base.WndProc(ref m);
    }

    public void ReleaseDockOnExit() { try { FlushNote(); bar.Remove(); } catch (Exception) { } }

    public void ShotDock(int logicalW, int logicalH)
    {
        _ = Handle;
        W = logicalW; H = logicalH;
        dockRect = new Rectangle(Left, Top, (int)Math.Round(W * scale), (int)Math.Round(H * scale));
        docked = true;
        ApplyScale();
    }

    void SetAlwaysOnTop(bool on)
    {
        state.Settings.AlwaysOnTop = on;
        TopMost = on;
        SaveNow();
        Render();
    }

    void StyleMenu(ContextMenuStrip m)
    {
        m.Renderer = new ToolStripProfessionalRenderer(new DarkColors()) { RoundedEdges = false };
        m.ForeColor = Theme.Ink; m.BackColor = Theme.PanelBack;
        m.Font = new Font("Segoe UI", 9.5f);
        m.ShowImageMargin = false; m.ShowCheckMargin = true;
    }

    void Populate(ContextMenuStrip m, EventItem target)
    {
        m.Items.Clear();
        ToolStripMenuItem Add(string text, Action a, bool? check = null, bool enabled = true)
        {
            var it = new ToolStripMenuItem(text) { Enabled = enabled, Checked = check == true, ForeColor = enabled ? Theme.Ink : Theme.Faint };
            it.Click += (_, _) => a();
            m.Items.Add(it);
            return it;
        }
        if (target != null)
        {
            string shown = target.Name.Length > 28 ? target.Name.Substring(0, 27) + "…" : target.Name;
            Add($"Edit “{shown}”…", () => OpenEditor(target));
            Add("Delete this countdown", () => { Store.Delete(state, target.Id); SaveNow(); Render(); });
            m.Items.Add(new ToolStripSeparator());
        }
        Add("Add countdown…", () => OpenEditor(null));
        m.Items.Add(new ToolStripSeparator());
        Add("Always on top", () => SetAlwaysOnTop(!state.Settings.AlwaysOnTop), state.Settings.AlwaysOnTop);
        Add("Dark backdrop (turn off for bare type)", () => { state.Settings.Backdrop = !state.Settings.Backdrop; SaveNow(); Render(); }, state.Settings.Backdrop);
        Add("Start with Windows", () => Autostart.Set(!Autostart.IsEnabled()), CanAutostart && Autostart.IsEnabled(), CanAutostart);
        Add("Dock to right edge (reserves screen space)", () => SetDocked(!state.Settings.Docked), state.Settings.Docked);
        Add("Sticky note...", OpenNoteEditor);
        var noteColors = new ToolStripMenuItem("Note color") { ForeColor = Theme.Ink };
        noteColors.DropDown.Renderer = m.Renderer; noteColors.DropDown.BackColor = Theme.PanelBack; noteColors.DropDown.ForeColor = Theme.Ink;
        for (int i = 0; i < NotePaper.Names.Length; i++)
        {
            int idx = i;
            var c = new ToolStripMenuItem(NotePaper.Names[i]) { Checked = state.Settings.NoteColor == idx, ForeColor = Theme.Ink };
            c.Click += (_, _) => { state.Settings.NoteColor = idx; SaveNow(); Render(); };
            noteColors.DropDownItems.Add(c);
        }
        m.Items.Add(noteColors);
        Add("Reset position", () =>
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);
            ShowWidget();
        }, null, !docked);
        m.Items.Add(new ToolStripSeparator());
        Add(Visible ? "Hide widget" : "Show widget", ToggleVisible);
        Add("Quit", Quit);
    }

    // ---------------------------------------------------------------- dev: screenshots

    /// <summary>Renders the widget over a sample wallpaper gradient and saves it. Used by --shot only.</summary>
    public void SaveShot(string path, bool hoverUi = true, bool edit = false)
    {
        _ = Handle;
        mouseInside = hoverUi;
        if (hover.Kind == Kind.None && edit) hover = new Hit(Kind.RowEdit, 0);
        Render();
        using var bg = new Bitmap(surface.Width, surface.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bg))
        {
            // Busy teal "lake" wallpaper with fake desktop icons, like a real cluttered desktop.
            using var br = new LinearGradientBrush(new Rectangle(0, 0, bg.Width, bg.Height), Color.FromArgb(96, 160, 160), Color.FromArgb(60, 110, 120), 80f);
            g.FillRectangle(br, 0, 0, bg.Width, bg.Height);
            using var iconBr = new SolidBrush(Color.FromArgb(235, 240, 200, 90));
            using var lblBr = new SolidBrush(Color.White);
            using var lblFont = new Font("Segoe UI", 9f * scale, GraphicsUnit.Pixel);
            string[] labels = { "Client 1", "Client 2", "Defragg Stuff", "YOWL SEO", "Davinci Resolve", "Spot", "Notes", "Invoices" };
            for (int i = 0; i < labels.Length; i++)
            {
                float ix = (30 + (i % 3) * 105) * scale, iy = (120 + (i / 3) * 110) * scale;
                g.FillRectangle(iconBr, ix, iy, 34 * scale, 26 * scale);
                g.DrawString(labels[i], lblFont, lblBr, ix - 6 * scale, iy + 32 * scale);
            }
            g.DrawImageUnscaled(surface.Bmp, 0, 0);
        }
        bg.Save(path, ImageFormat.Png);
    }

    public void ShotScrollTo(float y) { scrollTarget = scrollY = Math.Clamp(y, 0, MaxScroll(state.Events.Count)); }
    public void ShotSelect(EventItem ev) { state.SelectedId = ev?.Id; }
    public void ShotHover(Kind k, int index) { hover = new Hit(k, index); }
    public AppState ShotState => state;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleaseDockOnExit(); // never leave a strip of the screen reserved
            surface?.Dispose(); listBmp?.Dispose();
            foreach (var f in bigFonts.Values) f.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "CountdownWidget";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(ValueName) is string;
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(ValueName, "\"" + Environment.ProcessPath + "\"");
        else k.DeleteValue(ValueName, false);
    }
}
