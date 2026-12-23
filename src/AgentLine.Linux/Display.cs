namespace AgentLine;

/// <summary>
/// The text the widget shows for a session, shared by the panel widget (genmon), the tray
/// icon, the hover panel, notifications and status. The time functions are copied from
/// SessionRow.xaml.cs and the stats line from SessionDetails.xaml.cs, which are WPF controls
/// and can't be linked here. Keep them the same.
/// </summary>
public static class Display
{
    public static string StateName(DisplayState state) => state switch
    {
        DisplayState.Working => "working",
        DisplayState.NeedsYou => "needs_you",
        DisplayState.Quiet => "quiet",
        _ => "idle",
    };

    /// <summary>The palette key of the logo's colour (SessionRow.StateBrushKey).</summary>
    public static string StateBrushKey(DisplayState state, string agent) => state switch
    {
        DisplayState.Working => Agents.WorkingBrushKey(agent),
        DisplayState.NeedsYou => "NeedsYouBrush",
        _ => "IdleBrush",
    };

    /// <summary>
    /// The time text. Working: since the prompt. Needs you: how long it has waited. Quiet: how
    /// long nothing has happened. Idle: how long ago it finished. Brief (the widget, short of
    /// room): "Now" for "Just now", and quiet as "12m ago".
    /// </summary>
    public static string TimeFor(SessionState session, DisplayState state, DateTimeOffset now, bool brief = false) => state switch
    {
        DisplayState.Working => FormatElapsed(now - (session.TurnStartedAt ?? now)),
        DisplayState.NeedsYou => FormatElapsed(now - (session.NeedsYouSince ?? session.UpdatedAt ?? now)),
        DisplayState.Quiet => brief
            ? FormatRough(session.SinceUpdate(now)) + " ago"
            : "no update for " + FormatRough(session.SinceUpdate(now)),
        _ => session.SinceUpdate(now) < TimeSpan.FromMinutes(1)
            ? (brief ? "Now" : "Just now")
            : FormatRough(session.SinceUpdate(now)) + " ago",
    };

    // Exact, for a running turn: "45s", "2m 04s", "1h 05m".
    public static string FormatElapsed(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}m";
        if (t.TotalMinutes >= 1) return $"{t.Minutes}m {t.Seconds:00}s";
        return $"{t.Seconds}s";
    }

    // Rough, for things in the past: "12m", "3h", "2d".
    public static string FormatRough(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}d";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h";
        return $"{Math.Max(1, (int)t.TotalMinutes)}m";
    }

    /// <summary>"project | model" as on line 2 ("" parts left out).</summary>
    public static string ProjectAndModel(SessionState s, bool project = true, bool model = true)
    {
        string m = model ? ModelName.Shorten(s.Model) : "";
        string p = project ? s.Project : "";
        if (p.Length > 0 && m.Length > 0) return p + " | " + m;
        return p.Length > 0 ? p : m;
    }

    /// <summary>
    /// "12 Tool calls \u00b7 3 Files edited \u00b7 Accept edits \u00b7 Open 1h 05m", each part
    /// only when known (SessionDetails.Stats).
    /// </summary>
    public static string Stats(SessionState s, DateTimeOffset now)
    {
        var parts = new List<string>();
        if (s.TurnToolCalls is int calls and > 0)
            parts.Add(calls == 1 ? "1 Tool call" : $"{calls} Tool calls");
        if (s.TurnFiles is { Count: > 0 } files)
            parts.Add(files.Count == 1 ? "1 File edited" : $"{files.Count} Files edited");
        if (!string.IsNullOrEmpty(s.Mode))
            parts.Add(s.Mode);
        if (s.SessionStartedAt is DateTimeOffset started)
            parts.Add("Open " + FormatElapsed(now - started));
        return string.Join(" \u00b7 ", parts);
    }

    /// <summary>The folder with the home folder as "~" (SessionDetails.ShortFolder).</summary>
    public static string ShortFolder(string cwd)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (cwd.Length == 0)
            return "";
        if (home.Length > 1 && cwd.StartsWith(home, StringComparison.Ordinal)
            && (cwd.Length == home.Length || cwd[home.Length] == '/'))
            return "~" + cwd[home.Length..];
        return cwd;
    }

    /// <summary>
    /// The widget's two lines in one, parts joined by a middle dot:
    /// "Editing auth.ts . my-project . Opus 5.5 . 2m 04s".
    /// </summary>
    public static string Line(SessionState s, DateTimeOffset now)
    {
        DisplayState state = s.GetDisplayState(now);
        var parts = new List<string> { s.ActionWithSummary() };
        if (s.Project.Length > 0) parts.Add(s.Project);
        string model = ModelName.Shorten(s.Model);
        if (model.Length > 0) parts.Add(model);
        parts.Add(TimeFor(s, state, now));
        return string.Join(" \u00b7 ", parts);
    }

    /// <summary>The session in full, as plain lines: for tooltips (SessionDetails' content).</summary>
    public static List<string> DetailLines(SessionState s, DateTimeOffset now)
    {
        DisplayState state = s.GetDisplayState(now);
        var lines = new List<string> { s.ActionWithSummary(names: 3) };
        string two = ProjectAndModel(s);
        lines.Add((two.Length > 0 ? two + "   " : "") + TimeFor(s, state, now));
        string folder = ShortFolder(s.Cwd);
        if (folder.Length > 0) lines.Add(folder);
        string stats = Stats(s, now);
        if (stats.Length > 0) lines.Add(stats);
        return lines;
    }
}
