using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentLine;

/// <summary>What the box shows for a session, worked out from its file and the clock.</summary>
public enum DisplayState
{
    Working,
    NeedsYou,
    Idle,
    /// <summary>
    /// Says working or needs-you, but nothing has changed for a long time. Not every agent (or
    /// version) fires a hook on a denied prompt or Esc, and none on a crash, so the file may simply be out of date (hooks/README.md).
    /// </summary>
    Quiet,
}

/// <summary>
/// One session's state file, as written by the hook. Format: hooks/README.md.
/// [JsonPropertyName] maps the snake_case JSON names to C# property names.
/// </summary>
public sealed class SessionState
{
    /// <summary>A file with no update for this long is ignored (e.g. left behind by a crash).</summary>
    public static readonly TimeSpan HideAfter = TimeSpan.FromHours(24);

    /// <summary>
    /// How far ahead of the clock an update time may be before it counts as wrong (the hook and
    /// the app share one clock, so only a clock put back, or a damaged file, gets past this).
    /// </summary>
    private static readonly TimeSpan FutureSlack = TimeSpan.FromMinutes(2);

    /// <summary>
    /// A file with no agent process recorded and no update for this long is deleted (see
    /// IsAbandoned): kept that long so a crash's file can still be looked at.
    /// </summary>
    private static readonly TimeSpan ForgetAfter = TimeSpan.FromDays(7);

    [JsonPropertyName("session_id")] public string SessionId { get; set; } = "";
    /// <summary>
    /// Which coding agent the session belongs to: "claude-code", "codex" or "antigravity". Files from before
    /// AgentLine 1.2.0 have no such field; they are all Claude Code's.
    /// </summary>
    [JsonPropertyName("agent")] public string Agent { get; set; } = Agents.ClaudeCode;
    [JsonPropertyName("state")] public string State { get; set; } = "idle";
    [JsonPropertyName("action")] public string Action { get; set; } = "";
    [JsonPropertyName("project")] public string Project { get; set; } = "";
    /// <summary>Model id such as "claude-opus-5-5"; "" until the hook has seen one.</summary>
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("turn_started_at")] public DateTimeOffset? TurnStartedAt { get; set; }
    [JsonPropertyName("updated_at")] public DateTimeOffset? UpdatedAt { get; set; }
    // When it started waiting for the user (needs_you only). Files from an older hook lack it.
    [JsonPropertyName("needs_you_since")] public DateTimeOffset? NeedsYouSince { get; set; }
    /// <summary>Full working folder; "" in files that lack it.</summary>
    [JsonPropertyName("cwd")] public string Cwd { get; set; } = "";
    [JsonPropertyName("session_started_at")] public DateTimeOffset? SessionStartedAt { get; set; }

    // Stats for the hover panel (hook 1.1.0 and later; null in older files, then left out).
    /// <summary>The permission mode as display text, e.g. "Accept edits"; "" for the default.</summary>
    [JsonPropertyName("mode")] public string? Mode { get; set; }
    [JsonPropertyName("turn_tool_calls")] public int? TurnToolCalls { get; set; }
    /// <summary>Files edited this turn, each once. Only the count is shown.</summary>
    [JsonPropertyName("turn_files")] public List<string>? TurnFiles { get; set; }

    /// <summary>
    /// The agent's process the session runs in (claude.exe, codex.exe...), and when it started
    /// (Windows reuses ids). Missing in files from older hooks, or if the hook couldn't find
    /// the process. Hooks before 1.2.0 wrote them as claude_pid / claude_started_at.
    /// </summary>
    [JsonPropertyName("agent_pid")] public int? AgentPidField { get; set; }
    [JsonPropertyName("agent_started_at")] public DateTimeOffset? AgentStartedAtField { get; set; }
    [JsonPropertyName("claude_pid")] public int? OldClaudePid { get; set; }
    [JsonPropertyName("claude_started_at")] public DateTimeOffset? OldClaudeStartedAt { get; set; }
#if AGENTLINE_LINUX
    // Linux: the agent's start in clock ticks after boot, and the id of that boot. Unlike
    // agent_started_at (worked out from the boot time, which moves when the clock is stepped)
    // they never change while the process runs, so IsDead goes by them when the file has them.
    [JsonPropertyName("agent_start_ticks")] public long? AgentStartTicks { get; set; }
    [JsonPropertyName("agent_boot_id")] public string? AgentBootId { get; set; }
#endif

    /// <summary>The agent's process id, from whichever name the file uses.</summary>
    [JsonIgnore] public int? AgentPid => AgentPidField ?? OldClaudePid;
    [JsonIgnore] public DateTimeOffset? AgentStartedAt => AgentStartedAtField ?? OldClaudeStartedAt;

    /// <summary>The agent's name for people, e.g. "Codex".</summary>
    [JsonIgnore] public string AgentName => Agents.DisplayName(Agent);

    /// <summary>
    /// True for a file left behind with no agent process to check (an older hook, or one that
    /// couldn't find the agent) and no update for a week: nothing will update it again, and it
    /// would otherwise be read at every reload for good. One with a process is IsDead's to judge.
    /// </summary>
    public bool IsAbandoned(DateTimeOffset now) => AgentPid == null && SinceUpdate(now) > ForgetAfter;

    /// <summary>
    /// True when the session's agent process is gone, e.g. its terminal was closed with X or
    /// it crashed, so SessionEnd never ran. Without a recorded process we can't tell: the
    /// 24 h HideAfter limit hides it, and IsAbandoned deletes it after a week.
    /// </summary>

#if AGENTLINE_LINUX
    public bool IsDead() =>
        AgentPid is int pid
        && (AgentStartTicks is long ticks && AgentBootId is { Length: > 0 } bootId
            ? !ProcessCheck.IsRunning(pid, ticks, bootId)
            : AgentStartedAt is DateTimeOffset started && !ProcessCheck.IsRunning(pid, started));
#else
    public bool IsDead() =>
        AgentPid is int pid && AgentStartedAt is DateTimeOffset started
        && !ProcessCheck.IsRunning(pid, started);
#endif

    /// <summary>
    /// The folder the hook writes to. AGENTLINE_STATE_DIR overrides it, for trying the app
    /// with made-up files without touching the real ones.
    /// </summary>
    public static string FolderPath { get; } =
        Environment.GetEnvironmentVariable("AGENTLINE_STATE_DIR") is { Length: > 0 } dir
            ? dir
#if AGENTLINE_LINUX
            // Linux: without DoNotVerify .NET gives "" while ~/.local/share doesn't exist yet.
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                    Environment.SpecialFolderOption.DoNotVerify),
                "AgentLine", "state");
#else
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AgentLine", "state");
#endif

    private DateTimeOffset LastUpdate => UpdatedAt ?? DateTimeOffset.MinValue;

    public TimeSpan SinceUpdate(DateTimeOffset now) => now - LastUpdate;

    public bool IsStale(DateTimeOffset now) => SinceUpdate(now) > HideAfter;

    /// <summary>
    /// True for a session nothing has happened in yet: opened (or resumed, or restored by
    /// VS Code) but never prompted. The hook writes the action "Ready" only when it creates
    /// the file, and every event that does something replaces it, while compaction and a
    /// model switch leave it alone. These sessions don't count toward the box's "+N" and are
    /// listed last.
    /// </summary>
    public bool IsReady => State == "idle" && Action == "Ready";

    /// <summary>
    /// The action as shown. A finished turn ("Done", or "Stopped" when the user ended it) also says what it
    /// did, from what the hook already records for the turn: "Done · Edited invoice.py +2"
    /// with up to <paramref name="names"/> file names, else "Done · 14 Tool calls". Nothing
    /// else is read for it (no transcripts). Other actions are shown as they are.
    /// </summary>
    public string ActionWithSummary(int names = 1)
    {
        if (State != "idle" || Action is not ("Done" or "Stopped"))
            return Action;

        if (TurnFiles is { Count: > 0 } files)
        {
            // Just the file names: the folder is on the panel already, and full paths are long.
            var shown = files.Take(names).Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).ToList();
            if (shown.Count > 0)
            {
                int more = files.Count - shown.Count;
                return $"{Action} \u00b7 Edited {string.Join(", ", shown)}" + (more > 0 ? $" +{more}" : "");
            }
        }
        if (TurnToolCalls is int calls and > 0)
            return $"{Action} \u00b7 {calls} Tool call{(calls == 1 ? "" : "s")}";
        return Action;
    }

    public DisplayState GetDisplayState(DateTimeOffset now)
    {
        bool active = State is "working" or "needs_you";
        if (!active)
            return DisplayState.Idle;
        // Working or needs-you with no update for this long (a setting, 10 min unless
        // changed) is shown as quiet. So is one updated "in the future" (the clock was put
        // back since, or a damaged file): how long it has been can't be told, and it would
        // otherwise stay on top for good. Its next update brings it back.
        TimeSpan since = SinceUpdate(now);
        if (since > Settings.Current.QuietAfter || since < -FutureSlack)
            return DisplayState.Quiet;
        return State == "working" ? DisplayState.Working : DisplayState.NeedsYou;
    }

    /// <summary>
    /// The sessions worth showing (not stale), most important first: ones that need you,
    /// then working ones, then the rest, then Ready ones (see IsReady). Among active sessions the one prompted most recently
    /// comes first, so two busy sessions don't swap places on every tool call. Among the rest,
    /// the most recently updated. The box shows the first; the flyout lists them all.
    /// </summary>
    public static List<SessionState> Ordered(IEnumerable<SessionState> sessions, DateTimeOffset now) =>
        sessions
            .Where(s => !s.IsStale(now))
            .Select(s => (Session: s, Rank: s.Rank(now)))
            .OrderBy(x => x.Rank)
            .ThenByDescending(x => x.Rank < 2 ? (x.Session.TurnStartedAt ?? x.Session.LastUpdate) : x.Session.LastUpdate)
            .ThenBy(x => x.Session.SessionId, StringComparer.Ordinal)   // fixed order on a tie
            .Select(x => x.Session)
            .ToList();

    private int Rank(DateTimeOffset now) => GetDisplayState(now) switch
    {
        DisplayState.NeedsYou => 0,
        DisplayState.Working => 1,
        _ when IsReady => 3,
        _ => 2,
    };

    // The hook keeps its files far below this (its longest texts are limited); a bigger one
    // isn't a state file, and reading it would hold up the taskbar.
    private const long MaxFileSize = 1024 * 1024;

    /// <summary>
    /// Reads one state file, or returns null if it can't be read or parsed, or is far too big.
    /// </summary>
    public static SessionState? TryLoad(string file)
    {
        try
        {
            if (new FileInfo(file).Length > MaxFileSize)
                return null;
            SessionState? session = JsonSerializer.Deserialize<SessionState>(File.ReadAllText(file));
            session?.Tidy();
            return session;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // The hook replaces files whole, but a file can be mid-swap or vanish between
            // listing and reading.
            return null;
        }
    }

    // A null in the file is stored even in a property that isn't nullable (JsonSerializer
    // doesn't check), and would throw wherever the text is used: put the usual value back. Very
    // long texts are cut, as laying one out holds up the taskbar for seconds. The hook writes
    // neither, but a file from an older hook, or a damaged one, can hold them.
    private void Tidy()
    {
        SessionId = Limit(SessionId, 200);
        Agent = Agent is null ? Agents.ClaudeCode : Limit(Agent, 50);
        State = State is null ? "idle" : Limit(State, 50);
        Action = Limit(Action, 300);
        Project = Limit(Project, 200);
        Model = Limit(Model, 200);
        Cwd = Limit(Cwd, 2000);
        Mode = Limit(Mode, 100);
        // The end of a path is kept: it has the file's name.
        TurnFiles = TurnFiles?.Select(f => f is { Length: > 500 } ? f[^500..] : f ?? "").ToList();

        static string Limit(string? text, int max) =>
            text is null ? "" : text.Length > max ? text[..max] : text;
    }
}
