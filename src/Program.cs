using System.Security.Cryptography;
using System.Text;

namespace CountdownWidget;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        string dataDir = null, shotDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data" && i + 1 < args.Length) dataDir = args[++i];
            else if (args[i] == "--shot" && i + 1 < args.Length) shotDir = args[++i];
        }

        ApplicationConfiguration.Initialize();
        if (shotDir != null) return ShotMode.Run(shotDir);

        dataDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CountdownWidget");
        string tag = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataDir.ToLowerInvariant()))).Substring(0, 12);

        using var mutex = new Mutex(true, "Local\\CountdownWidget.Single." + tag, out bool first);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\CountdownWidget.Show." + tag);
        if (!first) { showSignal.Set(); return 0; } // already running: ask it to come forward

        using var widget = new Widget(dataDir);
        var listener = new Thread(() =>
        {
            while (showSignal.WaitOne())
            {
                try { widget.BeginInvoke(new Action(widget.ShowWidget)); } catch (Exception) { return; }
            }
        }) { IsBackground = true };
        listener.Start();

        AppDomain.CurrentDomain.ProcessExit += (_, _) => widget.ReleaseDockOnExit();
        widget.Show();
        Application.Run();
        return 0;
    }
}

/// <summary>Developer tool: <c>CountdownWidget.exe --shot DIR</c> renders sample screenshots using throwaway data.</summary>
internal static class ShotMode
{
    public static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        long now = TimeMath.NowMs();
        const long H = 3600_000, D = 24 * H;

        AppState Seed(params (string name, long target, string color)[] items)
        {
            var s = Store.Defaults();
            int i = 0;
            foreach (var (name, target, color) in items) Store.Upsert(s, null, name, target, color, now - (10 + i++) * D);
            s.SelectedId = s.Events.FirstOrDefault()?.Id;
            return s;
        }

        var many = Seed(
            ("Launch day", now + 24 * D + 2 * H + 3 * 60_000, "#ffb000"),
            ("Rent due", now + 3 * D + 2 * H, "#ff5a3c"),
            ("Dentist appointment", now + 6 * H + 25 * 60_000, "#6be585"),
            ("Product launch", now + 45 * D, "#5fd3e6"),
            ("Sister's wedding", now + 88 * D, "#ff7eb6"),
            ("Passport renewal window opens", now + 120 * D, "#c6a6ff"),
            ("Flight to Cebu", now + 9 * D + 5 * H, "#5fd3e6"),
            ("Car registration", now + 15 * D, "#ffb000"),
            ("Mom's birthday", now - 2 * D, "#ff7eb6"),
            ("Quarterly review", now - 9 * D, "#6be585"),
            ("Gym membership ends", now + 200 * D, "#ff5a3c"),
            ("New Year", now + 11 * D + 3 * H, "#c6a6ff"));
        many.Settings.AlwaysOnTop = false;

        void Shoot(string file, AppState st, Action<Widget> setup = null, bool hoverUi = true)
        {
            using var w = new Widget(dir, true, st);
            setup?.Invoke(w);
            w.SaveShot(Path.Combine(dir, file), hoverUi);
        }

        Shoot("main.png", many);
        Shoot("main-idle.png", many, hoverUi: false);
        Shoot("scrolled-mid.png", many, w => w.ShotScrollTo(100));
        Shoot("scrolled-end.png", many, w => w.ShotScrollTo(10000));
        Shoot("row-hover.png", many, w => w.ShotHover(Widget.Kind.Row, 2));
        Shoot("done.png", many, w => w.ShotSelect(many.Events.First(e => e.Target < now)));
        Shoot("hours-left.png", many, w => w.ShotSelect(many.Events.First(e => e.Name.StartsWith("Dentist"))));
        var soft = Seed(("Launch day", now + 24 * D + 2 * H, "#ffb000"), ("Rent due", now + 3 * D, "#ff5a3c"));
        soft.Settings.Backdrop = true;
        Shoot("few-soft-backdrop.png", soft);
        Shoot("empty.png", Store.Defaults());
        Shoot("docked.png", many, w => w.ShotDock(360, 760));
        const string sample = "Call Mom re: wedding seating\nSend invoice #1042 to Client 2\n\n- renew passport\n- book dentist\n- buy a gift for Sister";
        Shoot("docked-note.png", many, w => { w.ShotDock(360, 880); w.ShotNote(sample); });
        Shoot("docked-note-long.png", many, w => { w.ShotDock(360, 880); w.ShotNote(string.Join("\n", Enumerable.Range(1, 30).Select(i => $"{i}. Line item number {i} on the list"))); w.ShotNoteScroll(60); });
        Shoot("docked-note-empty.png", many, w => w.ShotDock(360, 880));
        var one = Seed(("Launch day", now + 24 * D + 2 * H, "#ffb000"));
        Shoot("docked-1event-fullheight.png", one, w => { w.ShotDock(360, 1032); w.ShotNote(sample); });
        Shoot("docked-1event-fullheight-empty.png", one, w => w.ShotDock(360, 1032));
        Shoot("docked-many-fullheight.png", many, w => { w.ShotDock(360, 1032); w.ShotNote(sample); });
        Shoot("docked-note-mint.png", many, w => { w.ShotDock(360, 880); w.ShotNote(sample); w.ShotNoteColor(2); });
        Shoot("docked-short-screen.png", many, w => { w.ShotDock(360, 640); w.ShotNote(sample); }); // too short for the note: it must hide, not squash the list

        // Editor dialog, rendered off-screen
        using (var ed = new EditorForm(many.Events[0]))
        {
            // Shown on-screen for a moment: system controls such as the calendar only paint for real.
            ed.StartPosition = FormStartPosition.Manual;
            ed.Location = new Point(60, 60);
            ed.TopMost = true;
            ed.Show();
            for (int i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(50); }
            using var bmp = new Bitmap(ed.Width, ed.Height);
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(ed.Location, Point.Empty, ed.Size);
            bmp.Save(Path.Combine(dir, "editor.png"), System.Drawing.Imaging.ImageFormat.Png);
            ed.Close();
        }
        // The in-place note editor, shown on-screen for a moment (real controls only paint for real).
        using (var ne = new NoteEditor("Call Mom re: wedding seating\r\nSend invoice #1042 to Client 2\r\n\r\n- renew passport", NotePaper.Of(0), new Rectangle(60, 60, 336, 214), 1f, _ => { }, () => { }))
        {
            ne.Show();
            for (int i = 0; i < 12; i++) { Application.DoEvents(); Thread.Sleep(50); }
            using var nb = new Bitmap(ne.Width, ne.Height);
            using (var g = Graphics.FromImage(nb)) g.CopyFromScreen(ne.Location, Point.Empty, ne.Size);
            nb.Save(Path.Combine(dir, "note-editor.png"), System.Drawing.Imaging.ImageFormat.Png);
            ne.Close();
        }
        Console.WriteLine("fonts: " + Theme.FontReport());
        Console.WriteLine("screenshots written to " + dir);
        return 0;
    }
}
