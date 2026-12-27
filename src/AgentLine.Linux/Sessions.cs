namespace AgentLine;

/// <summary>
/// Reads the state folder (SessionStore's job on Windows, without its WPF timers). The app
/// calls it with clearDead: a session whose agent process is gone without a SessionEnd
/// (terminal closed, crash) has its file deleted, as SessionStore does; nothing will ever
/// update it again. Sessions with no update for 24 h are left out by SessionState.Ordered, and
/// their files kept, as on Windows. The commands (status, genmon) only read.
/// </summary>
public static class Sessions
{
    public static List<SessionState> Load(bool clearDead)
    {
        var sessions = new List<SessionState>();
        try
        {
            if (!Directory.Exists(SessionState.FolderPath))
                return sessions;
            foreach (string file in Directory.EnumerateFiles(SessionState.FolderPath, "*.json"))
            {
                if (SessionState.TryLoad(file) is not SessionState s)
                    continue;   // mid-swap or broken: skipped this time
                if (s.IsDead() || s.IsAbandoned(DateTimeOffset.UtcNow))   // as on Windows (SessionStore)
                {
                    if (clearDead)
                        TryDelete(file);
                    continue;
                }
                sessions.Add(s);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder went away mid-listing: what was read so far.
        }
        return sessions;
    }

    /// <summary>The sessions as the widget lists them: Ready ones only if wanted, in its order.</summary>
    public static List<SessionState> Ordered(IEnumerable<SessionState> sessions, DateTimeOffset now) =>
        SessionState.Ordered(sessions.Where(s => Settings.Current.ShowReadySessions || !s.IsReady), now);

    /// <summary>The "+N": the others besides the first, not counting Ready ones.</summary>
    public static int Others(List<SessionState> ordered) => ordered.Skip(1).Count(s => !s.IsReady);

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Busy: skipped anyway, and the next reload tries again.
        }
    }
}
