using System.Text.Json;
using CountdownWidget;

// Zero-dependency tests: `dotnet run --project tests/CountdownWidget.Tests`
int passed = 0, failed = 0;
void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine("  ok  " + name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL  " + name + "\n      " + ex.Message); }
}
void Eq<T>(T expected, T actual, string what = "")
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what} expected <{expected}> but was <{actual}>");
}
void True(bool cond, string what) { if (!cond) throw new Exception("expected true: " + what); }

const long Day = 86_400_000, Hour = 3_600_000;
long NOW = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
AppState Norm(string json) { using var d = JsonDocument.Parse(json); return Store.Normalize(d.RootElement, NOW); }

/* ---- time helpers ---- */
Test("Breakdown splits days/hours/minutes/seconds", () =>
{
    var b = TimeMath.Breakdown(Day + Hour + 60_000 + 1000);
    Eq(false, b.Done); Eq(1L, b.Days); Eq(1, b.Hours); Eq(1, b.Minutes); Eq(1, b.Seconds);
});
Test("Breakdown is done at zero and below", () =>
{
    True(TimeMath.Breakdown(0).Done, "zero"); True(TimeMath.Breakdown(-5000).Done, "negative");
});
Test("Breakdown handles huge day counts (events years away)", () => Eq(20000L, TimeMath.Breakdown(20000 * Day + 5).Days));
Test("Short() picks the two biggest units", () =>
{
    Eq("12d 4h", TimeMath.Short(12 * Day + 4 * Hour + 99)); Eq("4h 12m", TimeMath.Short(4 * Hour + 12 * 60_000));
    Eq("12m 30s", TimeMath.Short(12 * 60_000 + 30_000)); Eq("30s", TimeMath.Short(30_000)); Eq("done", TimeMath.Short(-1));
});
Test("Ago() formats elapsed time", () =>
{
    Eq("3d ago", TimeMath.Ago(3 * Day)); Eq("2h ago", TimeMath.Ago(2 * Hour)); Eq("5m ago", TimeMath.Ago(300_000)); Eq("just now", TimeMath.Ago(10));
});
Test("Progress is clamped to 0..1", () =>
{
    Eq(0.5, TimeMath.Progress(0, 100, 50)); Eq(0.0, TimeMath.Progress(0, 100, -10));
    Eq(1.0, TimeMath.Progress(0, 100, 500)); Eq(1.0, TimeMath.Progress(100, 100, 100));
});
Test("Local time round-trips through unix ms", () =>
{
    var local = new DateTime(2026, 12, 25, 9, 30, 0, DateTimeKind.Unspecified);
    Eq(local, TimeMath.ToLocal(TimeMath.FromLocal(local)));
});

/* ---- storage ---- */
Test("Normalize survives garbage", () =>
{
    foreach (var junk in new[] { "null", "42", "\"x\"", "[]", "{\"events\":\"no\"}", "{\"events\":[1,null,\"a\",{}]}" })
        Eq(0, Norm(junk).Events.Count, junk);
});
Test("Normalize drops invalid events and repairs fields", () =>
{
    var longName = new string('x', 200);
    var s = Norm($$"""
    {"events":[
      {"id":"a","name":"  Trip  ","target":{{NOW + Day}},"color":"#ABCDEF","createdAt":{{NOW - Day}}},
      {"id":"b","name":"","target":{{NOW}}},
      {"id":"c","name":"No date"},
      {"id":"d","name":"Bad color","target":{{NOW + Day}},"color":"red; background:url(x)"},
      {"id":"a","name":"Duplicate id","target":{{NOW + Day}}},
      {"id":"e","name":"{{longName}}","target":{{NOW + Day}}},
      {"id":"../evil","name":"Weird id","target":{{NOW + Day}}},
      {"id":"f","name":"Far future","target":32503680000000},
      {"id":"g","name":"Text target","target":"soon"}
    ],"selectedId":"ghost"}
    """);
    Eq(4, s.Events.Count, "count");
    Eq("Trip", s.Events[0].Name); Eq("#abcdef", s.Events[0].Color);
    Eq("#ffb000", s.Events.First(e => e.Name == "Bad color").Color);
    Eq(60, s.Events.First(e => e.Name.StartsWith("xxx")).Name.Length);
    True(s.Events.First(e => e.Name == "Weird id").Id != "../evil", "unsafe id replaced");
    Eq(null, s.SelectedId);
});
Test("Normalize caps the event count", () =>
{
    var items = string.Join(",", Enumerable.Range(0, Store.MaxEvents + 50).Select(i => $"{{\"name\":\"e{i}\",\"target\":{NOW + Day}}}"));
    Eq(Store.MaxEvents, Norm($"{{\"events\":[{items}]}}").Events.Count);
});
Test("A complete settings file loads as is", () =>
{
    // Plain concatenation: the closing braces of nested JSON objects clash with interpolated raw strings.
    var s = Norm("{\"events\":[{\"id\":\"0b7e5c2e-1111-4222-8333-444455556666\",\"name\":\"LAUNCH DAY\",\"target\":" + (NOW + 24 * Day) +
        ",\"color\":\"#ffb000\",\"createdAt\":" + (NOW - Day) + ",\"notified\":false}]," +
        "\"selectedId\":\"0b7e5c2e-1111-4222-8333-444455556666\"," +
        "\"settings\":{\"alwaysOnTop\":false,\"bounds\":{\"x\":1500,\"y\":420}}}");
    Eq(1, s.Events.Count); Eq("LAUNCH DAY", s.Events[0].Name);
    Eq("0b7e5c2e-1111-4222-8333-444455556666", s.SelectedId);
    Eq(false, s.Settings.AlwaysOnTop); Eq(1500, s.Settings.Bounds.X); Eq(420, s.Settings.Bounds.Y);
});
Test("Upsert adds and edits, keeping id and createdAt", () =>
{
    var s = Store.Defaults();
    var a = Store.Upsert(s, null, "Launch", NOW + Day, "#ff5a3c", NOW);
    True(a != null && a.Id.Length > 0, "added"); Eq(NOW, a.CreatedAt); Eq(false, a.Notified);
    var b = Store.Upsert(s, a.Id, "Launch v2", NOW + Day, "#ff5a3c", NOW + 1000);
    Eq(1, s.Events.Count); Eq(a.Id, b.Id); Eq(NOW, b.CreatedAt); Eq("Launch v2", b.Name);
});
Test("Editing the date re-arms the notification; editing the name does not", () =>
{
    var s = Store.Defaults();
    var a = Store.Upsert(s, null, "X", NOW + 1000, null, NOW);
    Store.TakeDue(s, NOW + 2000);
    Eq(true, s.Events[0].Notified);
    Store.Upsert(s, a.Id, "X renamed", NOW + 1000, null, NOW + 3000);
    Eq(true, s.Events[0].Notified, "rename keeps notified");
    Store.Upsert(s, a.Id, "X renamed", NOW + 10 * Day, null, NOW + 3000);
    Eq(false, s.Events[0].Notified, "new date re-arms");
});
Test("Events added in the past never fire a notification", () =>
{
    var s = Store.Defaults();
    Store.Upsert(s, null, "Old", NOW - Day, null, NOW);
    Eq(0, Store.TakeDue(s, NOW).Count);
});
Test("Upsert rejects invalid input and a full list", () =>
{
    var s = Store.Defaults();
    Eq(null, Store.Upsert(s, null, "", NOW, null, NOW));
    Eq(null, Store.Upsert(s, null, "   ", NOW, null, NOW));
    Eq(null, Store.Upsert(s, null, "x", -5, null, NOW));
    for (int i = 0; i < Store.MaxEvents; i++) Store.Upsert(s, null, "e" + i, NOW + Day, null, NOW);
    Eq(null, Store.Upsert(s, null, "one too many", NOW + Day, null, NOW));
});
Test("TakeDue returns each finished event once", () =>
{
    var s = Store.Defaults();
    Store.Upsert(s, null, "Soon", NOW + 1000, null, NOW);
    Eq(0, Store.TakeDue(s, NOW).Count); Eq(1, Store.TakeDue(s, NOW + 1000).Count); Eq(0, Store.TakeDue(s, NOW + 5000).Count);
});
Test("Delete clears the selection", () =>
{
    var s = Store.Defaults();
    var a = Store.Upsert(s, null, "Del", NOW + Day, null, NOW);
    s.SelectedId = a.Id;
    Eq(true, Store.Delete(s, a.Id)); Eq(null, s.SelectedId); Eq(false, Store.Delete(s, "nope"));
});
Test("Save/Load round-trips; a corrupt file falls back and is kept", () =>
{
    var dir = Path.Combine(Path.GetTempPath(), "cw-test-" + Guid.NewGuid().ToString("N"));
    var file = Path.Combine(dir, "nested", "countdowns.json");
    try
    {
        var s = Store.Defaults();
        var e = Store.Upsert(s, null, "Persist me", NOW + Day, "#6be585", NOW);
        s.SelectedId = e.Id; s.Settings.Backdrop = true; s.Settings.Bounds = new Bounds { X = 10, Y = 20 };
        Store.Save(file, s);
        var back = Store.Load(file, NOW);
        Eq("Persist me", back.Events[0].Name); Eq(e.Id, back.SelectedId); Eq(true, back.Settings.Backdrop); Eq(20, back.Settings.Bounds.Y);
        File.WriteAllText(file, "{ not json");
        Eq(0, Store.Load(file, NOW).Events.Count);
        True(File.Exists(file + ".corrupt"), "corrupt copy kept");
        Eq(0, Store.Load(Path.Combine(dir, "missing.json"), NOW).Events.Count);
    }
    finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
});

/* ---- sticky note ---- */
string TempDir() => Path.Combine(Path.GetTempPath(), "cw-note-" + Guid.NewGuid().ToString("N"));
void Cleanup(string d) { try { Directory.Delete(d, true); } catch (IOException) { } }
Test("Note: a missing file loads as an empty note", () =>
{
    var d = TempDir();
    Eq("", new NoteStore(d).Load());
});
Test("Note: text round-trips exactly (unicode, blank lines, CRLF)", () =>
{
    var d = TempDir();
    try
    {
        var n = new NoteStore(d);
        string text = "Call Mom \u2013 wedding \u00A3250\r\n\r\n- passport \U0001F4C5\r\n  indented";
        n.Save(text);
        Eq(text, new NoteStore(d).Load());
        True(!File.Exists(n.FilePath + ".tmp"), "no temp file left behind");
    }
    finally { Cleanup(d); }
});
Test("Note: oversized text is capped, not lost to a crash", () =>
{
    var d = TempDir();
    try
    {
        var n = new NoteStore(d);
        n.Save(new string('x', NoteStore.MaxLength + 500));
        Eq(NoteStore.MaxLength, n.Load().Length);
    }
    finally { Cleanup(d); }
});
Test("Note: first save of each day keeps the previous version as a backup", () =>
{
    var d = TempDir();
    try
    {
        var n = new NoteStore(d);
        var day1 = new DateTime(2026, 12, 20, 9, 0, 0);
        n.Save("one", day1);                       // nothing to back up yet
        True(Directory.GetFiles(d, "sticky-note.backup-*").Length == 0, "no backup on first ever save");
        n.Save("two", day1);                       // first save over an existing note today -> backup holds "one"
        n.Save("three", day1.AddHours(3));         // same day: no second backup
        Eq("one", File.ReadAllText(Path.Combine(d, "sticky-note.backup-20261220.txt")));
        n.Save("four", day1.AddDays(1));           // next day: backup holds yesterday's last text
        Eq("three", File.ReadAllText(Path.Combine(d, "sticky-note.backup-20261221.txt")));
        Eq("four", n.Load());
    }
    finally { Cleanup(d); }
});
Test("Note: only the last 14 daily backups are kept", () =>
{
    var d = TempDir();
    try
    {
        var n = new NoteStore(d);
        var start = new DateTime(2026, 1, 1, 8, 0, 0);
        for (int i = 0; i < 25; i++) n.Save("day " + i, start.AddDays(i));
        var backups = Directory.GetFiles(d, "sticky-note.backup-*.txt").Select(Path.GetFileName).OrderBy(x => x).ToList();
        Eq(NoteStore.KeepBackups, backups.Count);
        Eq("sticky-note.backup-20260125.txt", backups.Last());
    }
    finally { Cleanup(d); }
});
Test("Note: clearing the note still leaves yesterday's text recoverable", () =>
{
    var d = TempDir();
    try
    {
        var n = new NoteStore(d);
        n.Save("important things", new DateTime(2026, 12, 20, 9, 0, 0));
        n.Save("", new DateTime(2026, 12, 21, 9, 0, 0));       // accidental select-all + delete
        Eq("", n.Load());
        Eq("important things", File.ReadAllText(Path.Combine(d, "sticky-note.backup-20261221.txt")));
    }
    finally { Cleanup(d); }
});
Test("Note color setting is read from the settings file and clamped", () =>
{
    var s = Norm("{\"settings\":{\"noteColor\":2}}");
    Eq(2, s.Settings.NoteColor);
    Eq(3, Norm("{\"settings\":{\"noteColor\":99}}").Settings.NoteColor);
    Eq(0, Norm("{\"settings\":{\"noteColor\":-4}}").Settings.NoteColor);
    Eq(0, Norm("{}").Settings.NoteColor);
});

Console.WriteLine(failed == 0 ? $"\nAll {passed} tests passed" : $"\n{failed} FAILED, {passed} passed");
return failed == 0 ? 0 : 1;
