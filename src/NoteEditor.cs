namespace CountdownWidget;

internal static class NotePaper
{
    public static readonly string[] Names = { "Yellow", "Pink", "Mint", "Blue" };
    public static readonly Color[] Papers =
    {
        Color.FromArgb(255, 226, 110), Color.FromArgb(255, 182, 202), Color.FromArgb(170, 232, 188), Color.FromArgb(168, 214, 255)
    };
    public static readonly Color Ink = Color.FromArgb(52, 42, 22);
    public static Color Of(int index) => Papers[Math.Clamp(index, 0, Papers.Length - 1)];
}

/// <summary>
/// Edits the note in place: a borderless text box that sits exactly over the note, so it feels like typing on the paper.
/// (The widget itself is a hand-drawn transparent window and cannot host a text box.) Every keystroke is reported;
/// Esc or clicking anywhere else closes it.
/// </summary>
internal sealed class NoteEditor : Form
{
    readonly TextBox box = new();
    readonly Action<string> changed;
    readonly Action closed;
    readonly Color paper;
    readonly float scale;

    public NoteEditor(string text, Color paper, Rectangle bounds, float scale, Action<string> changed, Action closed)
    {
        this.changed = changed; this.closed = closed; this.paper = paper; this.scale = scale;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Bounds = bounds;
        BackColor = paper;
        // Same inner margins as the drawn note, so text does not jump when editing starts.
        Padding = new Padding((int)(14 * scale), (int)(22 * scale), (int)(10 * scale), (int)(10 * scale));

        box.Multiline = true;
        box.BorderStyle = BorderStyle.None;
        box.BackColor = paper;
        box.ForeColor = NotePaper.Ink;
        box.Font = Theme.Make(Theme.Sans, 17 * scale);
        box.ScrollBars = ScrollBars.None; // the wheel still scrolls long notes; no native scrollbar on the paper
        box.AcceptsReturn = true;
        box.MaxLength = NoteStore.MaxLength;
        box.Dock = DockStyle.Fill;
        box.Text = text;
        box.TextChanged += (_, _) => this.changed(box.Text);
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Close(); }
            else if (e.Control && e.KeyCode == Keys.A) { e.SuppressKeyPress = true; box.SelectAll(); }
        };
        Controls.Add(box);
        Deactivate += (_, _) => { if (!IsDisposed) Close(); };
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
        box.Focus();
        box.SelectionStart = box.TextLength;
        box.ScrollToCaret();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // the darker adhesive strip along the top, like the drawn note
        using var band = new SolidBrush(Color.FromArgb(40, 0, 0, 0));
        e.Graphics.FillRectangle(band, 0, 0, Width, (int)(16 * scale));
        using var edge = new Pen(Color.FromArgb(60, 0, 0, 0));
        e.Graphics.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        closed();
    }

    public string CurrentText => box.Text;
}
