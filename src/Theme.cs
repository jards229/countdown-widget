using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace CountdownWidget;

internal static class Theme
{
    public static readonly Color Ink = Color.FromArgb(246, 241, 226);
    public static readonly Color Dim = Color.FromArgb(205, 208, 218);
    public static readonly Color Faint = Color.FromArgb(150, 154, 168);
    public static readonly Color Amber = Color.FromArgb(0xFF, 0xB0, 0x00);

    public static readonly string[] Palette = { "#ffb000", "#ff5a3c", "#6be585", "#5fd3e6", "#ff7eb6", "#c6a6ff" };

    // Dark surfaces for the editor and menus (the widget itself has no surface).
    public static readonly Color PanelBack = Color.FromArgb(20, 19, 16);
    public static readonly Color PanelLine = Color.FromArgb(58, 54, 44);
    public static readonly Color Field = Color.FromArgb(10, 9, 8);

    public static Color Parse(string hex) =>
        hex != null && hex.Length == 7 && hex[0] == '#'
            ? Color.FromArgb(Convert.ToInt32(hex.Substring(1, 2), 16), Convert.ToInt32(hex.Substring(3, 2), 16), Convert.ToInt32(hex.Substring(5, 2), 16))
            : Amber;

    static readonly HashSet<string> Installed = new(
        FontFamily.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);

    static FontFamily Pick(params string[] names)
    {
        foreach (var n in names) if (Installed.Contains(n)) return new FontFamily(n);
        return new FontFamily("Segoe UI");
    }

    // Bahnschrift ships with Windows 10/11; the fallbacks keep the app usable elsewhere.
    public static readonly FontFamily Display = Pick("Bahnschrift SemiBold Condensed", "Bahnschrift Condensed", "Bahnschrift", "Segoe UI");
    public static readonly FontFamily Sans = Pick("Bahnschrift SemiBold", "Bahnschrift", "Segoe UI");
    public static readonly FontFamily Mono = Pick("Consolas", "Cascadia Mono", "Courier New");

    public static Font Make(FontFamily fam, float px, bool bold = false)
    {
        var style = FontStyle.Regular;
        if (bold && fam.IsStyleAvailable(FontStyle.Bold)) style = FontStyle.Bold;
        else if (!fam.IsStyleAvailable(FontStyle.Regular)) style = fam.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Italic;
        return new Font(fam, px, style, GraphicsUnit.Pixel);
    }

    public static string FontReport() => $"display={Display.Name} sans={Sans.Name} mono={Mono.Name}";
}

/// <summary>Dark colors for the right-click and tray menus.</summary>
internal sealed class DarkColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Theme.PanelBack;
    public override Color MenuBorder => Theme.PanelLine;
    public override Color MenuItemBorder => Color.FromArgb(70, 66, 54);
    public override Color MenuItemSelected => Color.FromArgb(48, 45, 36);
    public override Color ImageMarginGradientBegin => Theme.PanelBack;
    public override Color ImageMarginGradientMiddle => Theme.PanelBack;
    public override Color ImageMarginGradientEnd => Theme.PanelBack;
    public override Color SeparatorDark => Theme.PanelLine;
    public override Color SeparatorLight => Theme.PanelLine;
    public override Color CheckBackground => Color.FromArgb(70, 55, 10);
    public override Color CheckSelectedBackground => Color.FromArgb(90, 70, 12);
    public override Color CheckPressedBackground => Color.FromArgb(90, 70, 12);
}

internal static class Gfx
{
    public static void Quality(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAlias; // ClearType cannot be used on a per-pixel-alpha surface
    }

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static Color WithAlpha(Color c, double a) => Color.FromArgb((int)Math.Clamp(a * 255, 0, 255), c);
}
