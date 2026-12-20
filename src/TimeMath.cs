namespace CountdownWidget;

/// <summary>Pure time helpers. No UI, so they are unit-tested.</summary>
public static class TimeMath
{
    public readonly record struct Parts(bool Done, long Days, int Hours, int Minutes, int Seconds);

    public static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static Parts Breakdown(long ms)
    {
        if (ms <= 0) return new Parts(true, 0, 0, 0, 0);
        long s = ms / 1000;
        long days = s / 86400; s %= 86400;
        int hours = (int)(s / 3600); s %= 3600;
        int minutes = (int)(s / 60);
        int seconds = (int)(s % 60);
        return new Parts(false, days, hours, minutes, seconds);
    }

    /// <summary>"12d 4h", "4h 12m", "12m 30s", "30s"; "done" once finished.</summary>
    public static string Short(long ms)
    {
        var b = Breakdown(ms);
        if (b.Done) return "done";
        if (b.Days > 0) return $"{b.Days}d {b.Hours}h";
        if (b.Hours > 0) return $"{b.Hours}h {b.Minutes}m";
        if (b.Minutes > 0) return $"{b.Minutes}m {b.Seconds}s";
        return $"{b.Seconds}s";
    }

    /// <summary>How long ago something ended: "3d ago", "2h ago", "5m ago", "just now".</summary>
    public static string Ago(long ms)
    {
        long s = Math.Max(0, ms) / 1000;
        if (s >= 86400) return $"{s / 86400}d ago";
        if (s >= 3600) return $"{s / 3600}h ago";
        if (s >= 60) return $"{s / 60}m ago";
        return "just now";
    }

    /// <summary>Fraction (0..1) of the wait that has elapsed.</summary>
    public static double Progress(long createdAt, long target, long now)
    {
        long span = target - createdAt;
        if (span <= 0) return 1;
        return Math.Clamp((now - createdAt) / (double)span, 0, 1);
    }

    public static string FormatTarget(long ms) =>
        DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("ddd, MMM d, yyyy, h:mm tt");

    public static DateTime ToLocal(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;

    public static long FromLocal(DateTime local) =>
        new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)).ToUnixTimeMilliseconds();
}
