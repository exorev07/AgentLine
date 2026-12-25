namespace AgentLine;

/// <summary>
/// Which finished turns the user has seen. A finished turn's logo tile is green (AgentLogo)
/// until then, so the green means "done, and you haven't looked yet", as in herdr. A turn
/// counts as seen once its session's window is in front (TerminalWindow.IsInFront, checked
/// every two seconds) or once the user clicks the session to bring it up. The next prompt
/// starts a new turn, which turns green again when it finishes.
///
/// Kept in memory only: after a restart, finished sessions are green until looked at again.
/// </summary>
internal static class DoneSeen
{
    // "session id|turn start" of every finished turn seen. The turn's start tells one turn
    // from the next; an old hook that doesn't record it gives one key per session.
    private static readonly HashSet<string> Seen = new();
    private static bool _checking;   // a check is running off the UI thread

    private static string Key(SessionState s) => $"{s.SessionId}|{s.TurnStartedAt?.UtcTicks}";

    // A finished turn ("Done", Codex's "Stopped"); not a session opened but never prompted.
    private static bool Finished(SessionState s) => s.State == "idle" && !s.IsReady;

    /// <summary>True if the session's turn is finished and the user hasn't seen it yet.</summary>
    public static bool IsNew(SessionState s) => Finished(s) && !Seen.Contains(Key(s));

    /// <summary>
    /// The user brought the session up (a click on the widget, a panel row or a notification).
    /// Only a finished turn is marked: a turn still running stays new once it finishes.
    /// </summary>
    public static void MarkSeen(SessionState s)
    {
        if (Finished(s))
            Seen.Add(Key(s));
    }

    /// <summary>
    /// Looks, off the UI thread, whether any new finished session's window is in front, and
    /// marks those seen; then calls <paramref name="redraw"/> on the UI thread if any were.
    /// Call it on the UI thread. Skipped while the last check is still running.
    /// </summary>
    public static void Check(IReadOnlyList<SessionState> sessions, Action redraw)
    {
        // Forget sessions that have ended, so the set doesn't grow for good.
        var open = sessions.Select(s => s.SessionId + "|").ToList();
        Seen.RemoveWhere(key => !open.Any(key.StartsWith));

        var unseen = sessions.Where(IsNew).ToList();
        if (unseen.Count == 0 || _checking)
            return;
        _checking = true;
        // IsInFront can ask herdr which tab it shows, which takes a moment: never on the UI
        // thread, as the widget shares the taskbar's input queue.
        var ui = TaskScheduler.FromCurrentSynchronizationContext();
        Task.Run(() => unseen.Where(TerminalWindow.IsInFront).ToList()).ContinueWith(check =>
        {
            _checking = false;
            if (check.IsFaulted)
            {
                ErrorLog.Write("DoneSeen.Check", check.Exception?.GetBaseException());
                return;
            }
            foreach (SessionState s in check.Result)
                Seen.Add(Key(s));
            if (check.Result.Count > 0)
                redraw();
        }, ui);
    }
}
