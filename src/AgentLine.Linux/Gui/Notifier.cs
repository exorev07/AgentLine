namespace AgentLine;

/// <summary>
/// Sends a desktop notification when a session starts waiting for the user, or finishes a turn,
/// unless that session's window is the one in front (the user is already looking). The same
/// rules and wording as the Windows app's Notifier.cs: needs you on by default, finished off;
/// the agent named while sessions of more than one agent are open; only changes since the last
/// look count (nothing for what was already so when AgentLine started). Clicking one brings the
/// session's window to the front.
/// </summary>
public sealed class Notifier : IDisposable
{
    private readonly DesktopNotifications _notifications = new();
    private readonly SessionWindows _windows;
    private readonly Action<string> _onClicked;   // with the session id

    private Dictionary<string, Seen>? _seen;
    private sealed record Seen(string State, DateTimeOffset? NeedsYouSince, DateTimeOffset? UpdatedAt);

    public Notifier(SessionWindows windows, Action<string> onClicked)
    {
        _windows = windows;
        _onClicked = onClicked;
    }

    /// <summary>Compares the sessions with those seen last time, and notifies about changes.</summary>
    public void Update(IReadOnlyCollection<SessionState> sessions, DateTimeOffset now)
    {
        var seen = new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);
        foreach (SessionState s in sessions)
        {
            seen[s.SessionId] = new Seen(s.State, s.NeedsYouSince, s.UpdatedAt);
            if (_seen != null && _seen.TryGetValue(s.SessionId, out Seen? before))
                Compare(before, s, sessions, now);
        }
        _seen = seen;
    }

    private void Compare(Seen before, SessionState s, IReadOnlyCollection<SessionState> all, DateTimeOffset now)
    {
        if (s.UpdatedAt == before.UpdatedAt || s.GetDisplayState(now) == DisplayState.Quiet)
            return;   // nothing new, or an old file come back into view
        Settings settings = Settings.Current;
        string project = s.Project.Length > 0 ? s.Project : s.AgentName;
        // With sessions from more than one agent open, say which agent it is
        // ("Codex \u00b7 weather-cli needs you"); with one agent, as before.
        if (s.Project.Length > 0 && all.Where(x => !x.IsStale(now)).Select(x => x.Agent).Distinct().Count() > 1)
            project = $"{s.AgentName} \u00b7 {project}";

        bool newWait = s.State == "needs_you"
            && (before.State != "needs_you" || (s.NeedsYouSince != null && s.NeedsYouSince != before.NeedsYouSince));
        if (newWait && settings.NotifyNeedsYou)
        {
            Send(s, $"{project} needs you", s.Action, "NeedsYouBrush");
            return;
        }

        // Finished a turn: Stop sets idle + "Done". A turn the user ended sends nothing.
        bool finished = s.State == "idle" && s.Action == "Done" && (before.State is "working" or "needs_you");
        if (finished && settings.NotifyFinished)
        {
            string text = s.TurnStartedAt is DateTimeOffset started && s.UpdatedAt is DateTimeOffset ended
                ? $"Finished in {Display.FormatElapsed(ended - started)}"
                : "Finished";
            string summary = s.ActionWithSummary();
            if (summary.Length > s.Action.Length)
                text += summary[s.Action.Length..];
            Send(s, $"{project} is done", text, Agents.WorkingBrushKey(s.Agent));
        }
    }

    private void Send(SessionState s, string title, string text, string colourKey)
    {
        if (_windows.IsInFront(s))
            return;   // the user is looking at it already
        string sessionId = s.SessionId;
        string icon = Logos.Png(s.Agent, Palette.Current.Rgb(colourKey), 64);
        _ = _notifications.ShowAsync(title, text, icon, Settings.Current.NotifySound, () => _onClicked(sessionId));
    }

    /// <summary>A plain message from the app itself (e.g. "No errors logged").</summary>
    public Task<bool> Message(string title, string text, Action? onClick) =>
        _notifications.ShowAsync(title, text, "", Settings.Current.NotifySound, onClick);

    public void Dispose() => _notifications.Dispose();
}
