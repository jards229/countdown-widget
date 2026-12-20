using System.Text.Json;
using System.Text.RegularExpressions;

namespace CountdownWidget;

public sealed class EventItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long Target { get; set; }          // unix ms (UTC)
    public string Color { get; set; } = Store.DefaultColor;
    public long CreatedAt { get; set; }
    public bool Notified { get; set; }
}

public sealed class Bounds { public int X { get; set; } public int Y { get; set; } }

public sealed class Settings
{
    public bool AlwaysOnTop { get; set; } = true;
    public int NoteColor { get; set; } = 0;   // 0 yellow, 1 pink, 2 mint, 3 blue
    public bool Docked { get; set; } = false; // reserve a strip on the right edge of the screen
    public bool Backdrop { get; set; } = true; // the dark panel behind the type; on by default so icons/wallpaper can't wash it out
    public Bounds Bounds { get; set; }
}

public sealed class AppState
{
    public List<EventItem> Events { get; set; } = new();
    public string SelectedId { get; set; }
    public Settings Settings { get; set; } = new();
}

/// <summary>
/// Plain-JSON storage with strict validation: any input (corrupt, hand-edited, hostile) normalizes to a valid state.
/// </summary>
public static class Store
{
    public const string DefaultColor = "#ffb000";
    public const int MaxEvents = 200;
    public const int MaxNameLength = 60;
    static readonly long MaxTarget = new DateTimeOffset(2200, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
    static readonly Regex ColorRe = new("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    static readonly Regex IdRe = new(@"^[\w-]{1,64}$", RegexOptions.Compiled);
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static AppState Defaults() => new();

    static EventItem CleanEvent(string id, string name, long target, string color, long createdAt, bool? notified, long now)
    {
        name = (name ?? "").Trim();
        if (name.Length > MaxNameLength) name = name.Substring(0, MaxNameLength);
        if (name.Length == 0 || target < 0 || target > MaxTarget) return null;
        return new EventItem
        {
            Id = id != null && IdRe.IsMatch(id) ? id : Guid.NewGuid().ToString(),
            Name = name,
            Target = target,
            Color = color != null && ColorRe.IsMatch(color) ? color.ToLowerInvariant() : DefaultColor,
            CreatedAt = createdAt > 0 && createdAt <= now ? createdAt : now,
            Notified = notified ?? target <= now
        };
    }

    static string Str(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static long? Num(JsonElement e, string prop)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(prop, out var v) || v.ValueKind != JsonValueKind.Number) return null;
        if (v.TryGetInt64(out long l)) return l;
        return v.TryGetDouble(out double d) && double.IsFinite(d) && Math.Abs(d) < 9e15 ? (long)Math.Round(d) : null;
    }

    static bool? Bool(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : null;

    /// <summary>Turns any parsed JSON into a valid state. Garbage in, defaults out; never throws.</summary>
    public static AppState Normalize(JsonElement root, long now)
    {
        var state = Defaults();
        if (root.ValueKind != JsonValueKind.Object) return state;
        var seen = new HashSet<string>();
        if (root.TryGetProperty("events", out var events) && events.ValueKind == JsonValueKind.Array)
        {
            foreach (var raw in events.EnumerateArray())
            {
                if (state.Events.Count >= MaxEvents) break;
                var t = Num(raw, "target");
                if (t == null) continue;
                var ev = CleanEvent(Str(raw, "id"), Str(raw, "name"), t.Value, Str(raw, "color"), Num(raw, "createdAt") ?? 0, Bool(raw, "notified"), now);
                if (ev == null || !seen.Add(ev.Id)) continue;
                state.Events.Add(ev);
            }
        }
        var sel = Str(root, "selectedId");
        if (sel != null && seen.Contains(sel)) state.SelectedId = sel;
        if (root.TryGetProperty("settings", out var s) && s.ValueKind == JsonValueKind.Object)
        {
            state.Settings.AlwaysOnTop = Bool(s, "alwaysOnTop") ?? true;
            state.Settings.Backdrop = Bool(s, "backdrop") ?? true;
            state.Settings.Docked = Bool(s, "docked") ?? false;
            state.Settings.NoteColor = (int)Math.Clamp(Num(s, "noteColor") ?? 0, 0, 3);
            if (s.TryGetProperty("bounds", out var b))
            {
                var x = Num(b, "x"); var y = Num(b, "y");
                if (x != null && y != null && Math.Abs(x.Value) < 100000 && Math.Abs(y.Value) < 100000)
                    state.Settings.Bounds = new Bounds { X = (int)x.Value, Y = (int)y.Value };
            }
        }
        return state;
    }

    public static AppState Load(string file, long? nowMs = null)
    {
        long now = nowMs ?? TimeMath.NowMs();
        string text;
        try { text = File.ReadAllText(file); }
        catch (Exception) { return Defaults(); } // first run
        try
        {
            using var doc = JsonDocument.Parse(text);
            return Normalize(doc.RootElement, now);
        }
        catch (JsonException)
        {
            try { File.Copy(file, file + ".corrupt", true); } catch (Exception) { /* best effort */ }
            return Defaults();
        }
    }

    public static void Save(string file, AppState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, Json));
        File.Move(tmp, file, true); // atomic replace, so a crash never leaves half a file
    }

    /// <summary>Add or edit an event. Returns the saved event, or null if the input is invalid or the list is full.</summary>
    public static EventItem Upsert(AppState state, string id, string name, long target, string color, long now)
    {
        var existing = id == null ? null : state.Events.FirstOrDefault(e => e.Id == id);
        if (existing == null && state.Events.Count >= MaxEvents) return null;
        // Re-arm the notification only when the target time actually changed.
        bool? notified = existing != null && existing.Target == target ? existing.Notified : target <= now;
        var ev = CleanEvent(existing?.Id, name, target, color, existing?.CreatedAt ?? now, notified, now);
        if (ev == null) return null;
        if (existing != null) state.Events[state.Events.IndexOf(existing)] = ev;
        else state.Events.Add(ev);
        return ev;
    }

    public static bool Delete(AppState state, string id)
    {
        int removed = state.Events.RemoveAll(e => e.Id == id);
        if (state.SelectedId == id) state.SelectedId = null;
        return removed > 0;
    }

    /// <summary>Events whose time has passed and that have not notified yet. Marks them notified.</summary>
    public static List<EventItem> TakeDue(AppState state, long now)
    {
        var due = state.Events.Where(e => !e.Notified && e.Target <= now).ToList();
        foreach (var e in due) e.Notified = true;
        return due;
    }
}
