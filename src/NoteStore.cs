using System.Text;

namespace CountdownWidget;

/// <summary>
/// The sticky note's text, as a plain UTF-8 file. Written atomically (temp file, then replace), and the first save
/// of each day first copies the previous version to a dated backup (the last 14 days are kept), so a bad edit or an
/// accidental "select all, delete" can always be undone from the data folder. No UI, so it is unit-tested.
/// </summary>
public sealed class NoteStore
{
    public const int MaxLength = 20000;
    public const int KeepBackups = 14;
    readonly string file;
    readonly string dir;

    public NoteStore(string dataDir)
    {
        dir = dataDir;
        file = Path.Combine(dataDir, "sticky-note.txt");
    }

    public string FilePath => file;

    public string Load()
    {
        try
        {
            string text = File.ReadAllText(file, Encoding.UTF8);
            return text.Length > MaxLength ? text.Substring(0, MaxLength) : text;
        }
        catch (Exception) { return ""; } // first run, or unreadable: start with an empty note, never crash
    }

    public void Save(string text, DateTime? now = null)
    {
        text ??= "";
        if (text.Length > MaxLength) text = text.Substring(0, MaxLength);
        Directory.CreateDirectory(dir);
        DailyBackup(now ?? DateTime.Now);
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, file, true); // atomic replace: a crash mid-save can never leave half a note
    }

    void DailyBackup(DateTime now)
    {
        if (!File.Exists(file)) return;
        string backup = Path.Combine(dir, $"sticky-note.backup-{now:yyyyMMdd}.txt");
        if (File.Exists(backup)) return;
        File.Copy(file, backup);
        foreach (var old in Directory.GetFiles(dir, "sticky-note.backup-*.txt").OrderByDescending(f => f).Skip(KeepBackups))
        {
            try { File.Delete(old); } catch (IOException) { /* best effort */ }
        }
    }
}
