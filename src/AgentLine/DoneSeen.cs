using System.IO;

namespace AgentLine;

/// <summary>
/// Which finished turns the user has seen. A finished turn's logo tile is green (AgentLogo)
/// until then, so the green means "done, and you haven't looked yet", as in herdr. A turn
/// counts as seen once its session's window is in front (TerminalWindow.IsInFront: in Windows
/// Terminal and herdr, its tab must be the one showing) or once the user clicks the session to
/// bring it up. The next prompt starts a new turn, which turns green again when it finishes.
///
/// A newly finished turn is checked at once and only turns green if the user isn't looking,
/// so a turn that finishes in front of the user never flashes green. What was seen is kept in
/// a small file in AgentLine's folder, so a restart doesn't turn seen sessions green again.
/// </summary>
internal static class DoneSeen
{
    // One line per finished turn seen: "session id|turn start".
    private static readonly string SeenFile = Path.Combine(ErrorLog.Folder, "done-seen.txt");

    // How often finished turns already found unseen are looked at again.
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(2);

    private static HashSet<string>? _seen;                       // loaded from SeenFile on first use
    private static readonly HashSet<string> Checked = new();     // looked at at least once this run
    private static bool _checking;                               // a check is running off the UI thread
    private static DateTime _lastCheck = DateTime.MinValue;

    private static HashSet<string> Seen => _seen ??= Load();

    // The turn's start tells one turn from the next; an old hook that doesn't record it gives
    // one key per session.
    private static string Key(SessionState s) => $"{s.SessionId}|{s.TurnStartedAt?.UtcTicks}";

    // A finished turn ("Done", or "Stopped" when the user ended it); not a session opened but never prompted.
    private static bool Finished(SessionState s) => s.State == "idle" && !s.IsReady;

    /// <summary>
    /// True if the session's turn is finished, has been looked at once, and the user hadn't
    /// seen it then or since. Until that first look it isn't green: it may be in front.
    /// </summary>
    public static bool IsNew(SessionState s)
    {
        if (!Finished(s))
            return false;
        string key = Key(s);
        return Checked.Contains(key) && !Seen.Contains(key);
    }

    /// <summary>
    /// True if the session's turn has just finished and hasn't been looked at yet, so it isn't
    /// known whether it will turn green (IsNew) or count as seen. Takes a moment (see Check).
    /// </summary>
    public static bool IsPending(SessionState s)
    {
        if (!Finished(s))
            return false;
        string key = Key(s);
        return !Checked.Contains(key) && !Seen.Contains(key);
    }

    /// <summary>
    /// The user brought the session up (a click on the widget, a panel row or a notification).
    /// Only a finished turn is marked: a turn still running stays new once it finishes.
    /// </summary>
    public static void MarkSeen(SessionState s)
    {
        if (Finished(s) && Seen.Add(Key(s)))
            Save();
    }

    /// <summary>
    /// Looks, off the UI thread, whether finished sessions not seen yet are in front, and
    /// marks those seen; then calls <paramref name="redraw"/> on the UI thread if anything
    /// changed. A newly finished turn is looked at right away, others every two seconds.
    /// Call it on the UI thread, as often as the widget redraws.
    /// </summary>
    public static void Check(IReadOnlyList<SessionState> sessions, Action redraw)
    {
        var unseen = sessions.Where(s => Finished(s) && !Seen.Contains(Key(s))).ToList();
        bool fresh = unseen.Any(s => !Checked.Contains(Key(s)));
        if (unseen.Count == 0 || _checking || (!fresh && DateTime.UtcNow - _lastCheck < CheckEvery))
            return;
        _checking = true;
        _lastCheck = DateTime.UtcNow;

        // IsInFront asks Windows Terminal (UI Automation) or herdr which tab shows, which
        // takes a moment: never on the UI thread, as the widget shares the taskbar's input queue.
        var ui = TaskScheduler.FromCurrentSynchronizationContext();
        Task.Run(() => unseen.Where(TerminalWindow.IsInFront).ToList()).ContinueWith(check =>
        {
            _checking = false;
            if (check.IsFaulted)
            {
                ErrorLog.Write("DoneSeen.Check", check.Exception?.GetBaseException());
                return;
            }
            bool changed = false;
            foreach (SessionState s in unseen)
                changed |= Checked.Add(Key(s));   // newly looked at: green from now on unless seen
            foreach (SessionState s in check.Result)
                changed |= Seen.Add(Key(s));
            if (check.Result.Count > 0)
                Forget(sessions);   // also saves
            if (changed)
                redraw();
        }, ui);
    }

    // Keeps only the open sessions' current turns, so the file stays small, and saves. Turns of
    // sessions that have ended go, and so do a session's earlier turns: only its latest turn
    // can be green.
    private static void Forget(IReadOnlyList<SessionState> sessions)
    {
        var current = sessions.Select(Key).ToHashSet();
        Seen.RemoveWhere(key => !current.Contains(key));
        Checked.RemoveWhere(key => !current.Contains(key));
        Save();
    }

    private static HashSet<string> Load()
    {
        try
        {
            if (File.Exists(SeenFile))
                return new HashSet<string>(File.ReadAllLines(SeenFile).Where(line => line.Contains('|')));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write("DoneSeen.Load", ex);   // then everything finished is new once more
        }
        return new HashSet<string>();
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(ErrorLog.Folder);
            File.WriteAllLines(SeenFile, Seen);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write("DoneSeen.Save", ex);   // remembered for this run only
        }
    }
}
