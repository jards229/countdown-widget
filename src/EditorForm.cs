using System.Drawing.Drawing2D;

namespace CountdownWidget;

/// <summary>Add / edit dialog. Dark, borderless, draggable. Uses an embedded calendar so nothing renders as a white native box.</summary>
internal sealed class EditorForm : Form
{
    readonly EventItem existing;
    readonly TextBox name = new();
    readonly TextBox time = new();
    readonly CalendarPicker calendar;
    readonly List<Panel> swatches = new();
    readonly Label error = new();
    readonly Button save = new(), cancel = new(), delete = new();
    string color;
    bool deleteArmed;

    public string EventName => name.Text.Trim();
    public long TargetMs { get; private set; }
    public string ColorHex => color;
    public bool Deleted { get; private set; }

    public EditorForm(EventItem ev)
    {
        existing = ev;
        color = ev?.Color ?? Theme.Palette[0];

        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        BackColor = Theme.PanelBack;
        ForeColor = Theme.Ink;
        ClientSize = new Size(340, 404);
        DoubleBuffered = true;
        KeyPreview = true;
        Font = new Font(Theme.Sans, 10f, FontStyle.Regular, GraphicsUnit.Point);
        Text = ev == null ? "New countdown" : "Edit countdown";

        var when = ev != null ? TimeMath.ToLocal(ev.Target) : DateTime.Today.AddDays(1).AddHours(9);

        AddLabel(ev == null ? "NEW COUNTDOWN" : "EDIT COUNTDOWN", 18, 14, Theme.Amber);
        AddLabel("EVENT", 18, 44, Theme.Faint);
        name.SetBounds(18, 62, 304, 28);
        name.MaxLength = Store.MaxNameLength;
        name.Text = ev?.Name ?? "";
        StyleBox(name);
        name.Font = new Font(Theme.Sans, 12f, FontStyle.Regular, GraphicsUnit.Point);

        AddLabel("DATE", 18, 102, Theme.Faint);
        calendar = new CalendarPicker(when.Date) { Bounds = new Rectangle(18, 120, 227, 162) };
        Controls.Add(calendar);

        AddLabel("TIME", 256, 102, Theme.Faint);
        time.SetBounds(256, 120, 66, 28);
        time.Text = when.ToString("h:mm tt");
        StyleBox(time);
        var hint = new Label { Text = "e.g. 9:00 AM or 21:30", AutoSize = false, Bounds = new Rectangle(256, 152, 70, 44), ForeColor = Theme.Faint, Font = new Font(Theme.Sans, 8f, FontStyle.Regular, GraphicsUnit.Point) };
        Controls.Add(hint);

        AddLabel("COLOR", 18, 294, Theme.Faint);
        for (int i = 0; i < Theme.Palette.Length; i++)
        {
            string hex = Theme.Palette[i];
            var p = new Panel { Bounds = new Rectangle(18 + i * 50, 314, 42, 22), Cursor = Cursors.Hand, BackColor = Theme.Parse(hex), Tag = hex };
            p.Paint += (s, e) => { if (hex == color) { using var pen = new Pen(Theme.Ink, 2) { Alignment = PenAlignment.Inset }; e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1); } };
            p.Click += (s, e) => { color = hex; foreach (var q in swatches) q.Invalidate(); Invalidate(); };
            swatches.Add(p); Controls.Add(p);
        }

        error.SetBounds(18, 346, 304, 18);
        error.ForeColor = Color.FromArgb(255, 122, 102);
        error.Font = new Font(Theme.Sans, 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        Controls.Add(error);

        StyleButton(save, "SAVE", 238, 366, true);
        StyleButton(cancel, "CANCEL", 150, 366, false);
        save.Click += (_, _) => TrySave();
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        AcceptButton = save; CancelButton = cancel;
        if (ev != null)
        {
            StyleButton(delete, "DELETE", 18, 366, false);
            delete.ForeColor = Color.FromArgb(255, 122, 102);
            delete.FlatAppearance.BorderColor = Color.FromArgb(90, 45, 39);
            delete.Click += (_, _) =>
            {
                if (!deleteArmed) { deleteArmed = true; delete.Text = "SURE?"; delete.BackColor = Color.FromArgb(255, 90, 60); delete.ForeColor = Color.FromArgb(20, 10, 7); return; }
                Deleted = true; DialogResult = DialogResult.OK; Close();
            };
        }
    }

    void AddLabel(string text, int x, int y, Color c)
    {
        var l = new Label { Text = text, AutoSize = true, Location = new Point(x, y), ForeColor = c, Font = new Font(Theme.Mono, 8.5f, FontStyle.Bold, GraphicsUnit.Point) };
        l.MouseDown += DragMove;
        Controls.Add(l);
    }

    void StyleBox(TextBox t)
    {
        t.BorderStyle = BorderStyle.FixedSingle;
        t.BackColor = Theme.Field;
        t.ForeColor = Theme.Ink;
        Controls.Add(t);
    }

    void StyleButton(Button b, string text, int x, int y, bool primary)
    {
        b.Text = text;
        b.SetBounds(x, y, 84, 30);
        b.FlatStyle = FlatStyle.Flat;
        b.Font = new Font(Theme.Mono, 8.5f, FontStyle.Bold, GraphicsUnit.Point);
        b.Cursor = Cursors.Hand;
        b.UseVisualStyleBackColor = false;
        if (primary) { b.BackColor = Theme.Amber; b.ForeColor = Color.FromArgb(18, 16, 10); b.FlatAppearance.BorderColor = Theme.Amber; }
        else { b.BackColor = Color.FromArgb(29, 27, 22); b.ForeColor = Theme.Ink; b.FlatAppearance.BorderColor = Color.FromArgb(74, 70, 58); }
        Controls.Add(b);
    }

    static bool TryParseTime(string s, out TimeSpan t)
    {
        t = default;
        foreach (var culture in new[] { System.Globalization.CultureInfo.CurrentCulture, System.Globalization.CultureInfo.InvariantCulture })
            if (DateTime.TryParse("2000-01-01 " + s.Trim(), culture, System.Globalization.DateTimeStyles.None, out var dt)) { t = dt.TimeOfDay; return true; }
        return false;
    }

    void TrySave()
    {
        if (EventName.Length == 0) { error.Text = "Give it a name."; name.Focus(); return; }
        if (!TryParseTime(time.Text, out var tod)) { error.Text = "Couldn't read that time. Try 9:00 AM or 21:30."; time.Focus(); return; }
        var local = calendar.Selected.Date + tod;
        TargetMs = TimeMath.FromLocal(local);
        DialogResult = DialogResult.OK;
        Close();
    }

    void DragMove(object s, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        Native.ReleaseCapture();
        Native.SendMessage(Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
    }

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); DragMove(this, e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var line = new Pen(Theme.PanelLine);
        e.Graphics.DrawRectangle(line, 0, 0, Width - 1, Height - 1);
        using var accent = new SolidBrush(Theme.Parse(color));
        e.Graphics.FillRectangle(accent, 1, 1, Width - 2, 3);
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); name.Focus(); name.SelectAll(); }
}
