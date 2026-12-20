using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace CountdownWidget;

/// <summary>A small dark month calendar, drawn by hand so it matches the widget (the native one ignores dark colors).</summary>
internal sealed class CalendarPicker : Control
{
    static readonly string[] Weekdays = { "S", "M", "T", "W", "T", "F", "S" };
    DateTime month;
    int hoverCell = -1, hoverNav = 0; // hoverNav: -1 prev, +1 next
    Font fTitle, fDay, fWeek;

    public DateTime Selected { get; private set; }

    public CalendarPicker(DateTime selected)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Selected = selected.Date;
        month = new DateTime(selected.Year, selected.Month, 1);
        Cursor = Cursors.Hand;
        TabStop = false;
    }

    float S => DeviceDpi / 96f;
    RectangleF Header => new(0, 0, Width, 30 * S);
    RectangleF Prev => new(0, 0, 34 * S, 30 * S);
    RectangleF Next => new(Width - 34 * S, 0, 34 * S, 30 * S);
    float TopOfGrid => 52 * S;
    float CellW => Width / 7f;
    float CellH => (Height - TopOfGrid - 2 * S) / 6f;

    DateTime FirstCell => month.AddDays(-(int)month.DayOfWeek);

    int CellAt(Point p)
    {
        if (p.Y < TopOfGrid) return -1;
        int c = (int)(p.X / CellW), r = (int)((p.Y - TopOfGrid) / CellH);
        return c is < 0 or > 6 || r is < 0 or > 5 ? -1 : r * 7 + c;
    }

    void Shift(int months)
    {
        var m = month.AddMonths(months);
        if (m.Year < 1971 || m.Year > 2199) return;
        month = m; Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int nav = Prev.Contains(e.Location) ? -1 : Next.Contains(e.Location) ? 1 : 0;
        int cell = CellAt(e.Location);
        if (nav != hoverNav || cell != hoverCell) { hoverNav = nav; hoverCell = cell; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverNav = 0; hoverCell = -1; Invalidate(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (Prev.Contains(e.Location)) { Shift(-1); return; }
        if (Next.Contains(e.Location)) { Shift(1); return; }
        int cell = CellAt(e.Location);
        if (cell < 0) return;
        Selected = FirstCell.AddDays(cell).Date;
        if (Selected.Month != month.Month) month = new DateTime(Selected.Year, Selected.Month, 1);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Shift(e.Delta > 0 ? -1 : 1); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float s = S;
        fTitle ??= new Font(Theme.Sans, 11f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        fDay ??= new Font(Theme.Sans, 12.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        fWeek ??= new Font(Theme.Mono, 10f * s, FontStyle.Bold, GraphicsUnit.Pixel);

        using (var bg = new SolidBrush(Theme.Field)) g.FillRectangle(bg, ClientRectangle);
        using (var line = new Pen(Theme.PanelLine)) g.DrawRectangle(line, 0, 0, Width - 1, Height - 1);
        var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        // header: ‹ December 2026 ›
        using (var title = new SolidBrush(Theme.Amber))
            g.DrawString(month.ToString("MMMM yyyy").ToUpperInvariant(), fTitle, title, Header, center);
        DrawArrow(g, Prev, -1, hoverNav == -1);
        DrawArrow(g, Next, 1, hoverNav == 1);

        using (var faint = new SolidBrush(Theme.Faint))
            for (int c = 0; c < 7; c++)
                g.DrawString(Weekdays[c], fWeek, faint, new RectangleF(c * CellW, 30 * s, CellW, 20 * s), center);

        var first = FirstCell;
        var today = DateTime.Today;
        for (int i = 0; i < 42; i++)
        {
            var d = first.AddDays(i);
            var r = new RectangleF((i % 7) * CellW, TopOfGrid + (i / 7) * CellH, CellW, CellH);
            var cell = RectangleF.Inflate(r, -2 * s, -2 * s);
            bool inMonth = d.Month == month.Month, sel = d.Date == Selected, hot = i == hoverCell;
            if (sel)
            {
                using var path = Gfx.RoundRect(cell, 4 * s);
                using var br = new SolidBrush(Theme.Amber);
                g.FillPath(br, path);
            }
            else if (hot)
            {
                using var path = Gfx.RoundRect(cell, 4 * s);
                using var br = new SolidBrush(Color.FromArgb(40, 255, 255, 255));
                g.FillPath(br, path);
            }
            if (d.Date == today && !sel)
            {
                using var path = Gfx.RoundRect(cell, 4 * s);
                using var pen = new Pen(Color.FromArgb(150, Theme.Amber), 1.2f);
                g.DrawPath(pen, path);
            }
            using var txt = new SolidBrush(sel ? Color.FromArgb(18, 16, 10) : inMonth ? Theme.Ink : Color.FromArgb(95, 92, 82));
            g.DrawString(d.Day.ToString(), fDay, txt, r, center);
        }
    }

    void DrawArrow(Graphics g, RectangleF r, int dir, bool hot)
    {
        float s = S, cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, a = 4 * s;
        using var pen = new Pen(hot ? Theme.Ink : Theme.Dim, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, new[] { new PointF(cx - dir * a * 0.6f, cy - a), new PointF(cx + dir * a * 0.6f, cy), new PointF(cx - dir * a * 0.6f, cy + a) });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { fTitle?.Dispose(); fDay?.Dispose(); fWeek?.Dispose(); }
        base.Dispose(disposing);
    }
}
