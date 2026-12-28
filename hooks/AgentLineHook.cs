// AgentLine hook.
//
// A coding agent runs this on its hook events, passing the event as JSON on stdin. It turns
// that event into one small state file per session, which the AgentLine taskbar app watches:
//
//     %LOCALAPPDATA%\AgentLine\state\<session_id>.json         (Claude Code)
//     %LOCALAPPDATA%\AgentLine\state\codex-<session_id>.json   (Codex)
//     %LOCALAPPDATA%\AgentLine\state\antigravity-<conversationId>.json   (Antigravity CLI)
//
// Claude Code runs it with no arguments, on SessionStart, UserPromptSubmit, PreToolUse,
// PermissionRequest, Notification, Stop, StopFailure, Interrupt, PostModelSwitch and SessionEnd.
// Codex runs it as "agentline-hook.exe --agent codex", on SessionStart, UserPromptSubmit,
// PreToolUse, PermissionRequest, PostToolUse, PreModelRequest, PostModelRequest, Stop,
// Interrupt and SessionEnd. Both send snake_case JSON with mostly the same field names.
// Antigravity runs it as "agentline-hook.exe --agent antigravity --event <Event>", on
// SessionStart, PreInvocation, PreToolUse, PostToolUse and Stop, and sends camelCase JSON of
// its own shape (see the Antigravity section below).
// Everything specific to one agent stays in this file: the app reads only the state files.
//
// See hooks/README.md for the file format.
//
// Rules this program keeps:
//   - It never reads the transcript, credentials or anything outside the state folder,
//     and never stores the prompt text. No network access.
//   - It never blocks Claude: it prints nothing and always exits 0, even on errors.
//     (Exit code 2 from a PreToolUse hook would block the tool.) Printing nothing also
//     matters because SessionStart and PostModelSwitch output is added to Claude's context.
//     Antigravity is the exception: it wants JSON on stdout from every hook, so for it the
//     hook prints "no opinion" first thing, before anything else can fail (AnswerAntigravity).
//
// Why C# and not a PowerShell script: this runs before every single tool call, so
// speed matters. Windows PowerShell took ~450 ms per call; this takes ~100 ms.
//
// Built with the C# compiler that ships inside Windows (.NET Framework 4.x), so no
// SDK is needed - see build.ps1. That compiler only knows C# 5, which is why this
// file avoids newer syntax such as $"..." strings and ?. operators.
//
// Set AGENTLINE_STATE_DIR to write somewhere else (used by the tests).
// AGENTLINE_PROCESS_NAMES (comma-separated, e.g. "pwsh.exe") changes which process counts
// as the agent when looking for it (also only for the tests).

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;   // JSON reader/writer built into .NET Framework

static class AgentLineHook
{
    const int StateVersion = 1;
    const int MaxActionLength = 120;   // the hover panel shows up to 2 lines of it
    const int MaxActionSearched = 2000;   // how much of it is searched for secrets
    const int MaxModelLength = 60;
    const int MaxTurnFiles = 200;      // edited files remembered per turn (only their count is shown)
    // Limits for the other texts an event brings, far above anything real. Without them one odd
    // path could make a state file of many MB, which the app would then have to read and draw.
    const int MaxProjectLength = 120;
    const int MaxCwdLength = 1024;
    const int MaxFileLength = 500;     // each remembered file; the end is kept, as it has the name
    const int MaxPromptIdLength = 200;
    // The "..." character as one symbol. Written as a code so this file stays plain
    // ASCII, which the built-in compiler reads the same way on every system.
    const char Ellipsis = (char)0x2026;

    // The agents this hook knows. The name is stored in the file's "agent" field.
    const string ClaudeCode = "claude-code";
    const string Codex = "codex";
    const string Antigravity = "antigravity";

    static int Main(string[] args)
    {
        try
        {
            Run(args);
        }
        catch
        {
            // Never let a failure reach the agent.
        }
        return 0;
    }

    static void Run(string[] args)
    {
        // "--agent codex" when Codex runs it; no arguments when Claude Code does (its hook
        // command has stayed the same since the first version).
        string agent = ClaudeCode;
        int at = Array.IndexOf(args, "--agent");
        if (at >= 0 && at + 1 < args.Length) agent = args[at + 1].ToLowerInvariant();
        // Antigravity also says which event it runs the hook for, in its command line.
        string eventArg = "";
        at = Array.IndexOf(args, "--event");
        if (at >= 0 && at + 1 < args.Length) eventArg = args[at + 1];
        if (agent == Antigravity) AnswerAntigravity(eventArg);   // before anything that could fail
        if (agent != ClaudeCode && agent != Codex && agent != Antigravity) return;   // unknown: do nothing

        var json = new JavaScriptSerializer();
        json.MaxJsonLength = int.MaxValue;   // tool input can include whole file contents

        // Read the event as UTF-8 (file names and commands can be non-English).
        string raw;
        using (var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)))
        {
            raw = reader.ReadToEnd();
        }
        if (raw.Trim().Length == 0) return;

        var evt = json.DeserializeObject(raw) as Dictionary<string, object>;
        if (evt == null) return;

        string sessionId = GetString(evt, "session_id");
        string eventName = GetString(evt, "hook_event_name");
        bool subagent = false;
        if (agent == Antigravity)
        {
            // camelCase, and the event comes from our own command line first (some builds
            // left hookEventName out). A subagent is a conversation of its own, whose
            // rootConversationId names the conversation that started it: its events go to
            // that conversation's file, so the widget shows one session, not two.
            sessionId = GetString(evt, "conversationId");
            eventName = eventArg.Length > 0 ? eventArg : GetString(evt, "hookEventName");
            string root = GetString(evt, "rootConversationId");
            if (root.Length > 0 && root != sessionId)
            {
                sessionId = root;
                subagent = true;
            }
        }

        // Session ids are UUIDs; refuse anything that could escape the state folder.
        if (!Regex.IsMatch(sessionId, "^[A-Za-z0-9_-]{1,128}\\z")) return;   // \z, not $: $ also matches before a final newline

#if AGENTLINE_LINUX
        // Everything this program creates is for the user alone (folders 700, files 600): home
        // folders are readable by other accounts on some distributions.
        umask(63);   // 077 in octal, which C# has no way to write
#endif
        string stateDir = Environment.GetEnvironmentVariable("AGENTLINE_STATE_DIR");
        if (string.IsNullOrEmpty(stateDir))
        {
#if AGENTLINE_LINUX
            // Linux: .NET gives "" for this folder (~/.local/share) while it doesn't exist, as
            // on a new account; the state folder would then be relative to wherever the agent
            // runs. So no check: the folder is created below.
            stateDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                    Environment.SpecialFolderOption.DoNotVerify),
                "AgentLine", "state");
            MakePrivate(stateDir);
#else
            stateDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AgentLine", "state");
#endif
        }
        // Codex and Antigravity files get a prefix ("codex-", "antigravity-"), so two agents'
        // session ids can never name the same file. Claude Code's keep the plain name older
        // versions wrote.
        string fileName = agent == ClaudeCode ? sessionId : agent + "-" + sessionId;
        string path = Path.Combine(stateDir, fileName + ".json");

#if AGENTLINE_LINUX
        // Several copies can run at once (parallel tool calls), so they take turns here too.
        // Not with a named Mutex: built ahead of time for Linux it locks only within one
        // process (tried: 40 copies at once lost 33 of 40 updates). A lock file does it.
        using (LinuxHookLock(stateDir))
        {
            HandleEvent(json, evt, agent, eventName, subagent, sessionId, stateDir, path);
        }
#else
        // Claude can run tools in parallel, so several copies of this program may run
        // at once for the same session. A named mutex makes them take turns.
        using (var mutex = new Mutex(false, @"Local\AgentLine-" + fileName))
        {
            bool locked;
            try { locked = mutex.WaitOne(2000); }
            catch (AbandonedMutexException) { locked = true; }   // previous holder crashed

            try
            {
                HandleEvent(json, evt, agent, eventName, subagent, sessionId, stateDir, path);
            }
            finally
            {
                if (locked) mutex.ReleaseMutex();
            }
        }
#endif
    }
#if AGENTLINE_LINUX

    [DllImport("libc", EntryPoint = "umask")]
    static extern uint umask(uint mask);

    // Closes a state folder that an older version left open to other accounts; that also covers
    // the files in it. Not done to a folder chosen with AGENTLINE_STATE_DIR.
    static void MakePrivate(string stateDir)
    {
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        try
        {
            // The IsWindows check is only for the compiler (warning CA1416): these calls don't
            // exist on Windows, and this code is only built for Linux.
            if (!OperatingSystem.IsWindows() && Directory.Exists(stateDir)
                && File.GetUnixFileMode(stateDir) != ownerOnly)
                File.SetUnixFileMode(stateDir, ownerOnly);
        }
        catch { }   // e.g. a link to someone else's folder: the event still gets handled
    }

    // Takes "hook.lock" in the state folder (the app reads only *.json there): .NET opens a
    // file with FileShare.None under an flock() lock, which ends with the process even if it
    // crashes. One lock for all sessions; each holds it for a few milliseconds. Like the
    // Windows mutex, after 2 s without it the event is handled anyway. Returns null then.
    static IDisposable LinuxHookLock(string stateDir)
    {
        try
        {
            Directory.CreateDirectory(stateDir);
            string lockPath = Path.Combine(stateDir, "hook.lock");
            DateTime giveUp = DateTime.UtcNow.AddMilliseconds(2000);
            while (true)
            {
                try
                {
                    return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    if (DateTime.UtcNow > giveUp) return null;
                    Thread.Sleep(5);   // another copy has it
                }
            }
        }
        catch
        {
            return null;
        }
    }
#endif

    static void HandleEvent(JavaScriptSerializer json, Dictionary<string, object> evt, string agent,
                            string eventName, bool subagent, string sessionId, string stateDir, string path)
    {
        bool codex = agent == Codex;
        bool antigravity = agent == Antigravity;
        // An Antigravity subagent's events land in the file of the conversation that started it
        // (see Run). Only its tool calls show there (what it is doing, or its question), and its
        // final Stop when the session was only waiting for it. Its other events (its own start,
        // model calls) say nothing about the session.
        if (subagent && eventName != "PreToolUse" && eventName != "PostToolUse" && eventName != "Stop") return;

        if (eventName == "SessionEnd")
        {
            // /clear ends the session and starts a new one in the same process, and that new
            // SessionStart doesn't say which model is in use. So keep it for that SessionStart.
            if (!codex && GetString(evt, "reason") == "clear") SaveModelForClear(json, stateDir, path);
            if (File.Exists(path)) File.Delete(path);
            return;
        }

        Directory.CreateDirectory(stateDir);   // does nothing if it already exists

        string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

        Dictionary<string, object> old = null;
        if (File.Exists(path))
        {
            try { old = json.DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>; }
            catch { }   // unreadable old file: start fresh
        }

        // A subagent never creates the file: its conversation's own events do that.
        if (subagent && old == null) return;

        string cwd = GetString(evt, "cwd");
        // Antigravity's cwd is empty without a workspace; then its first workspace folder.
        if (antigravity && cwd.Length == 0) cwd = FirstText(evt, "workspacePaths");
        // Claude Code tells its hooks the project folder. Only asked for Claude Code: a Codex
        // started from inside a Claude Code session would inherit the variable.
        string projectDir = agent == ClaudeCode ? Environment.GetEnvironmentVariable("CLAUDE_PROJECT_DIR") : "";
        if (string.IsNullOrEmpty(projectDir)) projectDir = cwd;

        // Start from the previous state, so whatever this event doesn't change carries over.
        string oldState = Carry(old, "state", "idle");
        string state = oldState;
        string action = Carry(old, "action", "");
        string sessionStartedAt = Carry(old, "session_started_at", now);
        string turnStartedAt = Carry(old, "turn_started_at", now);
        // The model id, e.g. "claude-opus-5-5". In Claude Code only SessionStart and
        // PostModelSwitch carry it, so every other event keeps the last value. Codex puts it on
        // almost every event (not SessionEnd), and fires nothing on /model, so there each
        // event that has it updates it.
        string model = Carry(old, "model", "");
        if (codex && GetString(evt, "model").Length > 0) model = GetString(evt, "model");
        // Antigravity likewise, as modelName (e.g. "gemini-helium-low"). Not a subagent's: it
        // may run on another model than the session.
        if (antigravity && !subagent && GetString(evt, "modelName").Length > 0) model = GetString(evt, "modelName");
        // Which prompt the session is working on. Every event carries it, and a message
        // sent while the agent is still working keeps the id of the prompt it joins.
        // Claude Code calls it prompt_id, Codex turn_id; stored as prompt_id either way.
        string oldPromptId = Carry(old, "prompt_id", "");
        string promptId = GetString(evt, codex ? "turn_id" : "prompt_id");
        if (promptId.Length > MaxPromptIdLength) promptId = promptId.Substring(0, MaxPromptIdLength);
        if (promptId.Length == 0) promptId = oldPromptId;
        // The agent's process this session runs in, so the app can tell when it has gone
        // (terminal closed with X, crash: SessionEnd never runs then). Looked up on every
        // event because a resumed session runs in a new process; kept if the lookup fails.
        // Files from before 1.2.0 called these claude_pid / claude_started_at.
        object agentPid = CarryValue(old, "agent_pid", "claude_pid");
        object agentStartedAt = CarryValue(old, "agent_started_at", "claude_started_at");
        int foundPid;
        DateTime foundStart;
        int found = codex
            ? FindCodexProcess(old, stateDir, path, out foundPid, out foundStart)
#if AGENTLINE_LINUX
            // Linux names a process by its "comm" (see ProcessSnapshot below).
            : antigravity ? FindAgentProcess("agy", out foundPid, out foundStart)
            : FindAgentProcess("claude,node", out foundPid, out foundStart);
#else
            // Antigravity's CLI runs hooks through cmd.exe, straight from agy.exe (seen live).
            : antigravity ? FindAgentProcess("agy.exe", out foundPid, out foundStart)
            : FindAgentProcess("claude.exe,node.exe", out foundPid, out foundStart);
#endif
        if (found > 0)
        {
            agentPid = foundPid;
            agentStartedAt = FormatStart(foundStart);
        }
        else if (found < 0)
        {
            agentPid = null;   // what was stored is known to be wrong (Codex's daemon)
            agentStartedAt = null;
        }
#if AGENTLINE_LINUX
        // Linux: the process's start in clock ticks after boot, and which boot. agent_started_at
        // is worked out from the boot time, which moves when the clock is stepped (a time sync
        // after boot), so the app compares these two instead: they never change while the
        // process runs. Kept and cleared together with agent_pid.
        object agentStartTicks = CarryValue(old, "agent_start_ticks", "agent_start_ticks");
        object agentBootId = CarryValue(old, "agent_boot_id", "agent_boot_id");
        if (found > 0)
        {
            long ticks;
            string bootId = BootId();
            bool known = TryGetStartTicks(foundPid, foundStart, out ticks) && bootId.Length > 0;
            agentStartTicks = known ? (object)ticks : null;
            agentBootId = known ? bootId : null;
        }
        else if (found < 0)
        {
            agentStartTicks = null;
            agentBootId = null;
        }
#endif
        // Stats for the hover panel, counted from the events alone (never the transcript):
        // tool calls this turn, and the distinct files edited this turn.
        int turnToolCalls = CarryInt(old, "turn_tool_calls");
        List<string> turnFiles = CarryList(old, "turn_files");
        // The permission mode as display text ("Accept edits"; "" for the default). Every
        // event should carry it; when one doesn't, the last value is kept.
        string mode = GetString(old, "mode");
        if (evt.ContainsKey("permission_mode")) mode = ModeLabel(GetString(evt, "permission_mode"));

        // The event the file records, which some of Antigravity's events look back at. A
        // subagent's events keep the session's own last event, except as noted below.
        string recordedEvent = subagent ? Carry(old, "event", eventName) : eventName;

        if (antigravity)
        {
            // Antigravity's events have the same names as some of Claude Code's but mean other
            // things, so they get a switch of their own. Seen live (agy 1.6.4): a turn is
            // [SessionStart, only for a new conversation] PreInvocation 0, then for each tool
            // PreToolUse and PostToolUse, then PreInvocation 1, 2, ..., then Stop. Nothing fires
            // for a permission prompt, its answer (unless approved: PostToolUse), Esc, /model,
            // /new or exit; see hooks/README.md.
            switch (eventName)
            {
                case "SessionStart":
                    // A new conversation, with its first prompt; PreInvocation follows at once.
                    // One agy.exe runs one conversation at a time, so a conversation that
                    // process had before (left by /new, which fires nothing) is over: drop it.
                    if (found > 0) DropOtherConversations(json, stateDir, path, foundPid, foundStart);
                    if (old != null) return;
                    action = "Ready";
                    break;

                case "PreInvocation":
                    // A model call. The first of a prompt (invocationNum 0) starts a new turn,
                    // except right after a Stop that wasn't final: a subagent was still running,
                    // and once it reports back the session calls the model again from 0, still
                    // for the same prompt. Later calls change nothing (the tools say more).
                    // A resumed conversation (agy -c) gets no SessionStart, so any event may be
                    // the first one its file sees.
                    // The session can also find the turn already ended by its subagent's Stop (see
                    // Stop below) when that came just before this call (the session goes on about
                    // 0.1 s after the subagent's message, which comes before its Stop): then too
                    // it goes on. Not later: a new prompt soon after "Done" is a new turn.
                    // After a Stop that wasn't final, too, only while the subagent was just heard
                    // from (its report back comes ~0.5 s before this call, seen live): a subagent
                    // killed in /agents fires nothing, so the file stays at that Stop, and the
                    // user's next prompt, a while later, is a new turn (seen live, agy 1.6.4).
                    int invocation = GetInt(evt, "invocationNum", -1);
                    string lastEvent = Carry(old, "event", "");
                    double quietFor = SecondsSince(Carry(old, "updated_at", ""));
                    bool waitedForSubagent = (state == "working" && lastEvent == "Stop" && quietFor < 10)
                        || (lastEvent == "SubagentStop" && quietFor < 2);
                    if (old != null && invocation != 0) return;
                    state = "working";
                    action = "Thinking";
                    if (old != null && waitedForSubagent) break;
                    turnStartedAt = now;
                    turnToolCalls = 0;
                    turnFiles.Clear();
                    break;

                case "PreToolUse":
                    Dictionary<string, object> call = evt.ContainsKey("toolCall")
                        ? evt["toolCall"] as Dictionary<string, object> : null;
                    string agyTool = GetString(call, "name").ToLowerInvariant();
                    Dictionary<string, object> agyArgs = call != null && call.ContainsKey("args")
                        ? call["args"] as Dictionary<string, object> : null;
                    // Counted before any permission prompt, as for Claude Code: a denial fires nothing.
                    turnToolCalls++;
                    AddAntigravityFiles(turnFiles, agyTool, agyArgs);
                    if (agyTool == "ask_question")
                    {
                        state = "needs_you";
                        action = "Has a question";
                    }
                    else
                    {
                        state = "working";
                        action = AntigravityToolAction(agyTool, agyArgs);
                    }
                    break;

                case "PostToolUse":
                    // Only an answered question matters: the session works on. Its result
                    // holds the answer, which is never read.
                    if (state != "needs_you" || Carry(old, "action", "") != "Has a question") return;
                    state = "working";
                    action = "Thinking";
                    break;

                case "Stop":
                    // A subagent's final Stop ends the turn only when the session has already
                    // stopped and was waiting for it: seen live, the session's own last Stop can
                    // come with fullyIdle false while its subagent finishes, and then nothing else
                    // follows. Recorded as "SubagentStop" for PreInvocation. Should the session go
                    // on after all (another subagent was still running), its next event makes it
                    // working again.
                    // The other way round, the subagent's Stop can also come just before the
                    // session's, which then still has fullyIdle false (Antigravity works it out
                    // as each hook runs, and the next hook saw it true; seen live). So a
                    // subagent's final Stop while the session works is remembered as
                    // "SubagentDone", and the session's next Stop counts as final.
                    if (subagent)
                    {
                        if (!GetBool(evt, "fullyIdle", true) || GetBool(evt, "continuationActive", false)) return;
                        if (state == "working" && Carry(old, "event", "") == "Stop")
                        {
                            state = "idle";
                            action = "Done";
                            recordedEvent = "SubagentStop";
                        }
                        else
                        {
                            recordedEvent = "SubagentDone";   // nothing else changes
                        }
                        break;
                    }
                    // fullyIdle false (or continuationActive): it stopped, but a subagent or a
                    // continuation is still running, so the turn goes on. The file still gets
                    // event "Stop", which the next PreInvocation looks for. Not when its subagent
                    // has just finished (see above).
                    bool continuing = GetBool(evt, "continuationActive", false);
                    if (continuing || (!GetBool(evt, "fullyIdle", true) && Carry(old, "event", "") != "SubagentDone"))
                    {
                        if (old == null) return;
                        break;
                    }
                    switch (GetString(evt, "terminationReason"))
                    {
                        case "USER_CANCELED":
                            // Docs only: Esc fired nothing at all in agy 1.6.4.
                            state = "idle";
                            action = "Stopped";
                            break;
                        case "ERROR":
                            state = "needs_you";
                            action = AgentErrorAction(evt);
                            break;
                        case "MAX_INVOCATIONS":
                        case "MAX_FORCED_INVOCATIONS":
                            state = "needs_you";
                            action = "Stopped: step limit reached";
                            break;
                        case "MAX_TOKEN_BUDGET_EXCEEDED":
                            state = "needs_you";
                            action = "Stopped: token budget reached";
                            break;
                        default:
                            // NO_TOOL_CALL (the usual end), TERMINAL_STEP_TYPE, ... or one added later.
                            state = "idle";
                            action = "Done";
                            break;
                    }
                    break;

                default:
                    return;   // PostInvocation (not installed) or an event added later
            }
        }
        else switch (eventName)
        {
            case "SessionStart":
                // Fires on startup, resume, /clear, compaction and fork. "model" can be missing
                // (e.g. after /clear); then the last known value is kept: from this session's
                // file, or after /clear from the cleared session's. Only a brand-new file
                // gets a state: compaction can happen mid-turn and must not change it.
                string startModel = GetString(evt, "model");
                if (startModel.Length > 0) model = startModel;
                if (!codex && old == null && found > 0)
                {
                    // Right after /clear: take the model the cleared session had, if it ran in
                    // this same process (see SaveModelForClear). The file is used up either way.
                    string cleared = TakeModelForClear(stateDir, foundPid, foundStart);
                    if (model.Length == 0) model = cleared;
                }
                if (old == null) action = "Ready";
                break;

            case "PostModelSwitch":
                // After /model, an automatic fallback, opusplan switching, or a resume.
                // (Claude Code 2.1.251 or later.) Changes the model only.
                if (codex) return;   // Claude Code only, like Notification and StopFailure
                string toModel = GetString(evt, "to_model");
                if (toModel.Length == 0) return;
                model = toModel;
                if (old == null) action = "Ready";
                break;

            case "UserPromptSubmit":
                // Also fires for a message typed while Claude is working, and for reports
                // from background agents. Those join the running turn and keep its
                // prompt_id, so they leave the clock and the state alone (as Claude Code's own
                // timer does). A new prompt gets a new id: new turn, the clock restarts.
                // After an API error (StopFailure, or Codex's failed PostModelRequest) the turn
                // is over, so even a resend that kept the id starts a new one.
                string lastEvent = Carry(old, "event", "");
                if ((state == "working" || state == "needs_you")
                    && promptId.Length > 0 && promptId == oldPromptId
                    && lastEvent != "StopFailure" && lastEvent != "PostModelRequest")
                    return;
                state = "working";
                action = "Thinking";
                turnStartedAt = now;
                turnToolCalls = 0;
                turnFiles.Clear();
                break;

            case "PreToolUse":
                string tool = GetString(evt, "tool_name");
                Dictionary<string, object> toolInput = evt.ContainsKey("tool_input")
                    ? evt["tool_input"] as Dictionary<string, object> : null;
                // Counted before the permission prompt (if any), so a call that is then
                // denied still counts: no hook fires on a denial.
                turnToolCalls++;
                AddEditedFiles(turnFiles, tool, toolInput, cwd);
                if (tool == "AskUserQuestion")
                {
                    state = "needs_you";
                    action = "Has a question";
                }
                else if (tool == "ExitPlanMode")
                {
                    state = "needs_you";
                    action = "Plan ready for review";
                }
                else
                {
                    state = "working";
                    action = FormatToolAction(tool, toolInput);
                }
                break;

            case "PermissionRequest":
                // Fires as the agent is about to show a permission prompt. This hook
                // prints nothing, so the prompt itself is left alone.
                state = "needs_you";
                action = "Needs permission";
                break;

            case "Notification":
                // Only some notifications mean "Claude is waiting for you". Others (sign-in,
                // plugins, the "still idle" reminder after Claude has finished) must not
                // change the state. Permission prompts are also caught earlier by
                // PermissionRequest; this notification only arrives ~6 s after the prompt.
                if (codex) return;
                string type = GetString(evt, "notification_type");
                string message = GetString(evt, "message");
                if (type == "permission_prompt"
                    || (type.Length == 0 && message.IndexOf("permission", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    state = "needs_you";
                    action = "Needs permission";
                }
                else if (type == "elicitation_dialog" || type == "elicitation_url_dialog"
                         || type == "agent_needs_input")
                {
                    state = "needs_you";
                    action = "Needs your input";
                }
                else
                {
                    return;   // nothing to change
                }
                break;

            case "Stop":
                state = "idle";
                action = "Done";
                break;

            case "StopFailure":
                // Fires instead of Stop when the turn ends on an API error (connection lost,
                // rate limit, server overloaded...). Claude has stopped and the user has to
                // resend, so it counts as waiting for them.
                if (codex) return;
                state = "needs_you";
                action = ErrorAction(evt);
                break;

            // ---- Codex only. Claude Code isn't set up to send these.

            case "PostToolUse":
                // Codex fires no event when you approve a permission prompt, only this one once
                // the approved tool has finished. So it ends a wait; otherwise there is nothing
                // to change (the next tool call or Stop says what happens next).
                if (!codex || state != "needs_you" || Carry(old, "event", "") != "PermissionRequest") return;
                state = "working";
                action = FormatToolAction(GetString(evt, "tool_name"),
                    evt.ContainsKey("tool_input") ? evt["tool_input"] as Dictionary<string, object> : null);
                break;

            case "PreModelRequest":
                // Codex calls the model again. After a failed call (written as an API error
                // below) that means it is retrying. Right after a PermissionRequest it means
                // the request was settled: nothing fires while a prompt waits for you (seen
                // live, 0.180), and Codex runs this hook before the call goes out, so it can't
                // arrive late. It comes ~10 s into a long approved command, when Codex checks
                // in with the model, so the wait ends then instead of when the command ends;
                // and when Codex's own reviewer (approvals_reviewer = auto_review) rejects a
                // request, no tool runs and this is the only sign. Background compaction
                // (kind other than "sampling") and sub-agents (agent_id) can call the model
                // while the session waits, so they don't count. Otherwise nothing changes.
                if (!codex || state != "needs_you") return;
                string afterEvent = Carry(old, "event", "");
                string kind = GetString(evt, "kind");
                bool settled = afterEvent == "PermissionRequest"
                    && (kind.Length == 0 || kind == "sampling")
                    && GetString(evt, "agent_id").Length == 0;
                if (afterEvent != "PostModelRequest" && !settled) return;
                state = "working";
                action = "Thinking";
                break;

            case "PostModelRequest":
                // A model call ended. Only a failed one matters: it is Codex's API error.
                if (!codex || GetString(evt, "status") != "failed") return;
                state = "needs_you";
                action = AgentErrorAction(evt);
                break;

            case "Interrupt":
                // Both agents fire this when you press Esc and when you deny a permission prompt:
                // the turn has stopped. (Claude Code since 2.1.335; its "reason" says which,
                // stop or permission_denied, but both end the turn the same way.) "Stopped"
                // rather than "Done", so the app sends no "is done" notification for a turn
                // you ended.
                state = "idle";
                action = "Stopped";
                break;

            default:
                return;   // an event we weren't set up for: leave the file alone
        }

        // Dictionary keeps insertion order when nothing is removed, so this is the
        // field order in the file.
        var output = new Dictionary<string, object>();
        output["version"] = StateVersion;
        output["agent"] = agent;
        output["session_id"] = sessionId;
        output["state"] = state;
        // Secrets are hidden before the final cut: half a key no longer looks like one.
        output["action"] = LimitText(HideSecrets(LimitText(action, MaxActionSearched)), MaxActionLength);
        output["project"] = LimitText(Leaf(projectDir), MaxProjectLength);
        output["model"] = LimitText(model, MaxModelLength);
        output["cwd"] = cwd.Length > MaxCwdLength ? cwd.Substring(0, MaxCwdLength) : cwd;
        output["event"] = recordedEvent;
        output["session_started_at"] = sessionStartedAt;
        output["turn_started_at"] = turnStartedAt;
        output["updated_at"] = now;
        // When the session started waiting for the user. Kept while it goes on waiting
        // (the permission Notification arrives ~6 s after PermissionRequest), so the app can
        // show how long it has been waiting.
        if (state == "needs_you")
            output["needs_you_since"] = oldState == "needs_you" ? Carry(old, "needs_you_since", now) : now;
        if (promptId.Length > 0) output["prompt_id"] = promptId;
        if (agentPid != null && agentStartedAt != null)
        {
            output["agent_pid"] = agentPid;
            output["agent_started_at"] = agentStartedAt;
#if AGENTLINE_LINUX
            if (agentStartTicks != null && agentBootId != null)
            {
                output["agent_start_ticks"] = agentStartTicks;
                output["agent_boot_id"] = agentBootId;
            }
#endif
        }
        output["mode"] = mode;
        output["turn_tool_calls"] = turnToolCalls;
        output["turn_files"] = turnFiles;

        WriteAtomically(path, json.Serialize(output));
    }

    // Turns a tool call into short display text, e.g. "Editing auth.ts".
    static string FormatToolAction(string tool, Dictionary<string, object> input)
    {
        string file = Leaf(GetString(input, "file_path"));

        switch (tool)
        {
            case "Edit":
            case "MultiEdit":    return "Editing " + file;
            case "Write":        return "Writing " + file;
            case "Read":         return "Reading " + file;
            case "NotebookEdit": return "Editing " + Leaf(GetString(input, "notebook_path"));
            case "Bash":
            case "PowerShell":
                // Prefer Claude's own one-line summary of the command, when given.
                string desc = GetString(input, "description");
                return desc.Length > 0 ? desc : "Running " + GetString(input, "command");
            case "Grep":         return "Searching for " + GetString(input, "pattern");
            case "Glob":         return "Finding " + GetString(input, "pattern");
            case "WebFetch":
                Uri uri;
                if (Uri.TryCreate(GetString(input, "url"), UriKind.Absolute, out uri))
                    return "Fetching " + uri.Host;
                return "Fetching a web page";
            case "WebSearch":    return "Searching the web";
            case "Task":
            case "Agent":
                string agentDesc = GetString(input, "description");
                return agentDesc.Length > 0 ? "Agent: " + agentDesc : "Running an agent";
            case "TodoWrite":    return "Updating the plan";
            case "apply_patch":  return PatchAction(PatchText(input));   // Codex's file edits
            case "Skill":        return "Using skill " + GetString(input, "skill");
        }

        if (tool.StartsWith("mcp__"))
        {
            // MCP tools are named mcp__<server>__<tool>.
            string[] parts = tool.Split(new[] { "__" }, StringSplitOptions.None);
            if (parts.Length >= 3) return "Using " + parts[1] + ": " + parts[2];
        }
        return "Using " + tool;
    }

    // Remembers the files an editing tool works on, once per turn (paths compared ignoring
    // case and slash style, as Windows does). Only the count is shown.
    static void AddEditedFiles(List<string> files, string tool, Dictionary<string, object> input, string cwd)
    {
        if (tool == "Edit" || tool == "MultiEdit" || tool == "Write") AddFile(files, GetString(input, "file_path"));
        else if (tool == "NotebookEdit") AddFile(files, GetString(input, "notebook_path"));
        else if (tool == "apply_patch")
        {
            // A Codex patch names its files relative to the working folder, or in full.
            foreach (PatchFile p in PatchFiles(PatchText(input)))
            {
                string file = p.Path;
                try { if (cwd.Length > 0 && !Path.IsPathRooted(file)) file = Path.GetFullPath(Path.Combine(cwd, file)); }
                catch { }   // an odd path: keep it as written
                AddFile(files, file);
            }
        }
    }

#if AGENTLINE_LINUX
    // Linux file names are case-sensitive and use only '/', so they are compared exactly.
    static void AddFile(List<string> files, string file)
    {
        if (file.Length == 0 || files.Count >= MaxTurnFiles) return;
        file = CutFile(file);
        foreach (string f in files)
        {
            if (string.Equals(f, file, StringComparison.Ordinal)) return;
        }
        files.Add(file);
    }
#else
    static void AddFile(List<string> files, string file)
    {
        if (file.Length == 0 || files.Count >= MaxTurnFiles) return;
        file = CutFile(file);
        string key = file.Replace('/', '\\');
        foreach (string f in files)
        {
            if (string.Equals(f.Replace('/', '\\'), key, StringComparison.OrdinalIgnoreCase)) return;
        }
        files.Add(file);
    }
#endif

    static string CutFile(string file)
    {
        return file.Length > MaxFileLength ? file.Substring(file.Length - MaxFileLength) : file;
    }

    // ------------------------------------------------------------ Codex patches

    // Codex edits files with its apply_patch tool, whose input is a patch in its own format:
    //     *** Begin Patch
    //     *** Update File: src/app.py
    //     @@ ...
    //     *** Add File: notes.txt
    //     *** End Patch
    // Only the "*** Add/Update/Delete File:" lines are read, for the file names.
    class PatchFile
    {
        public string Kind;   // Add, Update or Delete
        public string Path;
    }

    static string PatchText(Dictionary<string, object> input)
    {
        string text = GetString(input, "command");
        return text.Length > 0 ? text : GetString(input, "input");
    }

    // Plain text search, not a regular expression: one that also trims the spaces took 18 s on
    // a name with 20,000 spaces in it, and Codex waits for the hook.
    static List<PatchFile> PatchFiles(string patch)
    {
        var list = new List<PatchFile>();
        foreach (string line in patch.Split('\n'))
        {
            if (!line.StartsWith("*** ", StringComparison.Ordinal)) continue;
            foreach (string kind in new[] { "Add", "Update", "Delete" })
            {
                string start = "*** " + kind + " File:";
                if (!line.StartsWith(start, StringComparison.Ordinal)) continue;
                var p = new PatchFile();
                p.Kind = kind;
                p.Path = line.Substring(start.Length).TrimEnd('\r').Trim(' ');
                if (p.Path.Length > 0) list.Add(p);
                break;
            }
        }
        return list;
    }

    // "Editing app.py", "Writing notes.txt", "Deleting old.txt", or "Editing 3 files".
    static string PatchAction(string patch)
    {
        List<PatchFile> files = PatchFiles(patch);
        if (files.Count == 0) return "Editing files";
        if (files.Count > 1) return "Editing " + files.Count + " files";
        string verb = files[0].Kind == "Add" ? "Writing" : files[0].Kind == "Delete" ? "Deleting" : "Editing";
        return verb + " " + Leaf(files[0].Path);
    }

    // ------------------------------------------------------------ Antigravity

    // Antigravity wants valid JSON on stdout from every hook, and for PreToolUse a decision.
    // "allow" means "no opinion": its own permission rules still apply, prompts included
    // (it is not "auto_approve"). Older agy builds (up to 1.5.24) blocked the tool when a
    // PreToolUse hook printed nothing, printed {} or failed, so this is printed before the
    // event is even read, and nothing else is ever printed.
    static void AnswerAntigravity(string eventName)
    {
        try
        {
            Console.Out.Write(eventName == "PreToolUse" ? "{\"decision\":\"allow\"}" : "{}");
            Console.Out.Flush();
        }
        catch { }   // nobody reading: nothing to tell
    }

    // Turns an Antigravity tool call into display text. Its tools as seen live (agy 1.6.4):
    // read_file, edit_file and run_command {Path / CommandLine}, ask_question, invoke_subagent
    // {Role}, send_message; the docs also name view_file, write_to_file, replace_file_content
    // and browser_* tools. Most calls carry the model's own one-line summary, "toolSummary"
    // (e.g. "Run unit tests"), used when there is nothing more exact to say.
    static string AntigravityToolAction(string tool, Dictionary<string, object> args)
    {
        string summary = GetString(args, "toolSummary");
        string file = Leaf(AntigravityPath(args));
        switch (tool)
        {
            case "read_file":
            case "view_file":
                if (file.Length > 0) return "Reading " + file;
                break;
            case "edit_file":
            case "replace_file_content":
            case "multi_replace_file_content":
                if (file.Length > 0) return "Editing " + file;
                break;
            case "write_file":
            case "write_to_file":
                if (file.Length > 0) return "Writing " + file;
                break;
            case "run_command":
                return summary.Length > 0 ? summary : "Running " + GetString(args, "CommandLine");
            case "invoke_subagent":
                // Its Prompt is the session's own words to the subagent: never shown.
                string role = GetString(args, "Role");
                return role.Length > 0 ? "Agent: " + role : "Running an agent";
            case "send_message":
                return "Agent reporting back";   // a subagent's message to the session
        }
        if (tool.StartsWith("browser_", StringComparison.Ordinal)) return "Using the browser";
        if (summary.Length > 0) return summary;
        return tool.Length > 0 ? "Using " + tool : "Using a tool";
    }

    // Remembers the file an Antigravity editing tool works on (only the count is shown).
    static void AddAntigravityFiles(List<string> files, string tool, Dictionary<string, object> args)
    {
        switch (tool)
        {
            case "edit_file":
            case "replace_file_content":
            case "multi_replace_file_content":
            case "write_file":
            case "write_to_file":
                AddFile(files, AntigravityPath(args));
                break;
        }
    }

    // The file a tool call names: "Path" as seen live; the other names are from the docs.
    static string AntigravityPath(Dictionary<string, object> args)
    {
        foreach (string key in new[] { "Path", "AbsolutePath", "TargetFile", "FilePath" })
        {
            string value = GetString(args, key);
            if (value.Length > 0) return value;
        }
        return "";
    }

    // One agy.exe runs one conversation at a time. A new conversation (SessionStart) in it
    // means the one it had before is over, though nothing said so (/new fires no event): its
    // file goes, else the widget would list it until agy exits. Recognised by the process id
    // and start time its file names; files of other agy processes are left alone.
    static void DropOtherConversations(JavaScriptSerializer json, string stateDir, string ownFile,
                                       int pid, DateTime startedUtc)
    {
        try
        {
            foreach (string file in Directory.GetFiles(stateDir, Antigravity + "-*.json"))
            {
                if (string.Equals(file, ownFile, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var other = json.DeserializeObject(File.ReadAllText(file)) as Dictionary<string, object>;
                    if (other == null || !other.ContainsKey("agent_pid")
                        || Convert.ToString(other["agent_pid"]) != pid.ToString()) continue;
#if AGENTLINE_LINUX
                    if (!IsStart(StoredStart(other), pid, startedUtc)) continue;
#else
                    if (GetString(other, "agent_started_at") != FormatStart(startedUtc)) continue;
#endif
                    File.Delete(file);
                }
                catch { }   // mid-write or broken: leave it
            }
        }
        catch { }
    }

    // Claude Code's permission mode as the text the panel shows. The default mode shows
    // nothing; a mode added later shows its own name with spaces ("fooBar" -> "Foo bar").
    static string ModeLabel(string mode)
    {
        switch (mode)
        {
            case "":
            case "default":           return "";
            case "acceptEdits":       return "Accept edits";
            case "plan":              return "Plan mode";
            case "bypassPermissions": return "Bypass permissions";
            case "dontAsk":           return "Don't ask";
            case "auto":              return "Auto mode";
        }
        if (mode.Length > 60) mode = mode.Substring(0, 60);   // only 30 characters are kept below
        string spaced = Regex.Replace(mode, "([a-z])([A-Z])", "$1 $2").ToLowerInvariant();
        return LimitText(char.ToUpperInvariant(spaced[0]) + spaced.Substring(1), 30);
    }

    // Writes the file in one step: write a temp file, then rename it over the old one, so the
    // app can never see a half-written file. MoveFileEx with MOVEFILE_REPLACE_EXISTING is a
    // single rename: the name always points at the old or the new file. (File.Replace, used
    // before 1.2.0, moves the old file away first, so a folder listing could miss the file for
    // ~75 us; measured: ~2 listings per write in a tight loop.) Retries briefly in case the
    // app has the file open.
    // After /clear, Claude Code's new SessionStart has no "model", and the cleared session's
    // file is deleted just before it. So on SessionEnd with reason "clear" the model goes into
    // "clear-<pid>.model" in the state folder: the process's exact start time on line 1, the
    // model on line 2. The app reads only *.json, so it never sees these files. Written only
    // for /clear, and the next SessionStart deletes it, so none are left lying around.
    static string ClearFilePath(string stateDir, object pid)
    {
        return Path.Combine(stateDir, "clear-" + pid + ".model");
    }

    static void SaveModelForClear(JavaScriptSerializer json, string stateDir, string path)
    {
        if (!File.Exists(path)) return;
        Dictionary<string, object> old;
        try { old = json.DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>; }
        catch { return; }
        string model = GetString(old, "model");
        object pid = CarryValue(old, "agent_pid", "claude_pid");
#if AGENTLINE_LINUX
        string started = StoredStart(old);   // the ticks and boot id when it has them
#else
        string started = GetString(old, "agent_started_at");
#endif
        if (started.Length == 0) started = GetString(old, "claude_started_at");
        if (model.Length == 0 || !(pid is int) || started.Length == 0) return;
        File.WriteAllText(ClearFilePath(stateDir, pid), started + "\n" + model, new UTF8Encoding(false));
    }

    static string TakeModelForClear(string stateDir, int pid, DateTime startedUtc)
    {
        string file = ClearFilePath(stateDir, pid);
        if (!File.Exists(file)) return "";
        string model = "";
        try
        {
            string[] lines = File.ReadAllText(file).Split('\n');
            // The same pid with another start time is a different process that got the id later.
#if AGENTLINE_LINUX
            if (lines.Length == 2 && IsStart(lines[0], pid, startedUtc)) model = lines[1].Trim();
#else
            if (lines.Length == 2 && lines[0] == FormatStart(startedUtc)) model = lines[1].Trim();
#endif
        }
        catch { }
        try { File.Delete(file); } catch { }
        return model;
    }

#if AGENTLINE_LINUX
    // On Linux, File.Move with overwrite is one rename(2), which replaces the old file in a
    // single step, as MoveFileEx does on Windows; a reader holding the old file open doesn't
    // stop it, so there's nothing to retry.
    static void WriteAtomically(string path, string text)
    {
        string tmp = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        try
        {
            File.Move(tmp, path, true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
        }
    }
#else
    static void WriteAtomically(string path, string text)
    {
        string tmp = path + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        for (int i = 0; i < 10; i++)
        {
            if (MoveFileEx(tmp, path, MOVEFILE_REPLACE_EXISTING)) return;
            Thread.Sleep(20);   // most likely the app is reading it right now
        }
        try { File.Delete(tmp); } catch { }
    }

    const uint MOVEFILE_REPLACE_EXISTING = 0x1;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string existingName, string newName, uint flags);
#endif

    // ------------------------------------------------------------ finding the agent

    // Agents don't run hooks directly but through a shell (cmd, bash, PowerShell), so walk up
    // the chain of parent processes to the first one with one of the given names. Claude Code:
    // claude.exe (the native install) or node.exe (an npm install).
    // Returns 1 with its process id and start time (the app needs both, as Windows reuses
    // ids), or 0 when not found.
    static int FindAgentProcess(string defaultNames, out int pid, out DateTime startedUtc)
    {
        pid = 0;
        startedUtc = DateTime.MinValue;
        var snap = ProcessSnapshot.Take();
        if (snap == null) return 0;
        int nearest = snap.NearestAncestor(ProcessNames(defaultNames));
        if (nearest == 0 || !TryGetStartTime(nearest, out startedUtc)) return 0;
        pid = nearest;
        return 1;
    }

    // Codex is different: since 0.177 its hooks are run by one shared background process, the
    // "app-server daemon" (codex.exe under ~\.codex\packages\app-server-daemon\), not by the
    // codex.exe in your terminal. The daemon outlives every terminal and has no window, so it
    // is no use to the app. Codex tells hooks nothing about which terminal a session is in,
    // so the terminal's codex.exe is found by elimination:
    //   - the nearest codex.exe above the hook, if it isn't the daemon (older Codex, or a
    //     Codex that runs hooks itself);
    //   - else the session keeps the terminal it has while that is still running;
    //   - else it takes a running Codex terminal no other Codex session has claimed;
    //   - with several to choose from (or none free), the one started last before the session
    //     began (a new session in a terminal that already had one, e.g. /new, shares it).
    // With one Codex terminal open this is always right; with several started at about the
    // same time it can pick the wrong one. Only the process list, start times and exe paths
    // are looked at, nothing inside the processes.
    // Returns 1 (found), 0 (nothing better known: keep what is stored) or -1 (what is stored
    // is the daemon or gone, and nothing replaces it: clear it).
    static int FindCodexProcess(Dictionary<string, object> old, string stateDir, string ownFile,
                                out int pid, out DateTime startedUtc)
    {
        pid = 0;
        startedUtc = DateTime.MinValue;
        var snap = ProcessSnapshot.Take();
        if (snap == null) return 0;
#if AGENTLINE_LINUX
        HashSet<string> names = ProcessNames("codex");
#else
        HashSet<string> names = ProcessNames("codex.exe");
#endif

        int nearest = snap.NearestAncestor(names);
        if (nearest != 0 && !IsCodexDaemon(nearest))
        {
            if (!TryGetStartTime(nearest, out startedUtc)) return 0;
            pid = nearest;
            return 1;
        }

        // Every Codex terminal process: the right name, not the daemon. A terminal above the
        // hook counts too: the first Codex of the day starts the daemon as its own child, so
        // that terminal is the daemon's parent. It isn't taken for granted, though: the daemon
        // serves terminals started later as well, so it goes through the same steps as the rest.
        var candidates = new List<KeyValuePair<int, DateTime>>();
        foreach (KeyValuePair<int, string> p in snap.ExeNames)
        {
            DateTime start;
            if (names.Contains(p.Value) && !IsCodexDaemon(p.Key)
                && TryGetStartTime(p.Key, out start))
                candidates.Add(new KeyValuePair<int, DateTime>(p.Key, start));
        }

        // Keep the terminal it has while that is still running.
        string oldPid = old != null && old.ContainsKey("agent_pid") ? Convert.ToString(old["agent_pid"]) : "";
#if AGENTLINE_LINUX
        string oldStart = StoredStart(old);
#else
        string oldStart = GetString(old, "agent_started_at");
#endif
        foreach (KeyValuePair<int, DateTime> c in candidates)
        {
#if AGENTLINE_LINUX
            if (c.Key.ToString() == oldPid && IsStart(oldStart, c.Key, c.Value))
#else
            if (c.Key.ToString() == oldPid && FormatStart(c.Value) == oldStart)
#endif
            {
                pid = c.Key;
                startedUtc = c.Value;
                return 1;
            }
        }

        // Terminals other Codex sessions have already claimed.
        var claimed = new HashSet<string>();
        try
        {
            foreach (string file in Directory.GetFiles(stateDir, "codex-*.json"))
            {
                if (string.Equals(file, ownFile, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var other = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file)) as Dictionary<string, object>;
                    if (other != null && other.ContainsKey("agent_pid"))
#if AGENTLINE_LINUX
                        claimed.Add(Convert.ToString(other["agent_pid"]) + "|" + StoredStart(other));
#else
                        claimed.Add(Convert.ToString(other["agent_pid"]) + "|" + GetString(other, "agent_started_at"));
#endif
                }
                catch { }   // mid-write or broken: it claims nothing
            }
        }
        catch { }

        var free = new List<KeyValuePair<int, DateTime>>();
        foreach (KeyValuePair<int, DateTime> c in candidates)
        {
#if AGENTLINE_LINUX
            // Claimed by its ticks and boot id, or by its start time in a file without them.
            if (claimed.Contains(c.Key + "|" + TicksStart(c.Key, c.Value))) continue;
#endif
            if (!claimed.Contains(c.Key + "|" + FormatStart(c.Value))) free.Add(c);
        }

        DateTime sessionStart;
        if (!DateTime.TryParse(GetString(old, "session_started_at"), null,
                System.Globalization.DateTimeStyles.AdjustToUniversal, out sessionStart))
            sessionStart = DateTime.UtcNow;
        KeyValuePair<int, DateTime> best;
        if (!PickLatestBefore(free.Count > 0 ? free : candidates, sessionStart, out best))
            return oldPid.Length > 0 ? -1 : 0;   // no Codex terminal at all
        pid = best.Key;
        startedUtc = best.Value;
        return 1;
    }

    // The process started last at or before the given time (a session starts after its
    // terminal), or, if all started later, the one started last.
    static bool PickLatestBefore(List<KeyValuePair<int, DateTime>> list, DateTime before,
                                 out KeyValuePair<int, DateTime> best)
    {
        best = new KeyValuePair<int, DateTime>(0, DateTime.MinValue);
        bool foundBefore = false;
        foreach (KeyValuePair<int, DateTime> c in list)
        {
            bool isBefore = c.Value <= before.AddSeconds(5);
            if (best.Key == 0 || (isBefore && !foundBefore) || (isBefore == foundBefore && c.Value > best.Value))
            {
                best = c;
                foundBefore = isBefore;
            }
        }
        return best.Key != 0;
    }

    // Codex's shared hook runner: its exe lives under ...\app-server-daemon\ (tests set
    // AGENTLINE_DAEMON_PATH_PART to pose another process as the daemon).
    static bool IsCodexDaemon(int pid)
    {
        string part = Environment.GetEnvironmentVariable("AGENTLINE_DAEMON_PATH_PART");
#if AGENTLINE_LINUX
        if (string.IsNullOrEmpty(part)) part = "/app-server-daemon/";
#else
        if (string.IsNullOrEmpty(part)) part = "\\app-server-daemon\\";
#endif
        string exe = ExePath(pid);
        return exe.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // AGENTLINE_PROCESS_NAMES (tests only) replaces the agent's process names.
    static HashSet<string> ProcessNames(string defaultNames)
    {
        string namesSetting = Environment.GetEnvironmentVariable("AGENTLINE_PROCESS_NAMES");
        if (string.IsNullOrEmpty(namesSetting)) namesSetting = defaultNames;
        return new HashSet<string>(namesSetting.Split(','), StringComparer.OrdinalIgnoreCase);
    }

    static string FormatStart(DateTime startedUtc)
    {
        return startedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ");
    }

#if AGENTLINE_LINUX
    // ---- Linux: the same lookups, read from /proc (files anyone may read; nothing inside the
    // processes). /proc/<pid>/stat has the process's name ("comm", field 2), its parent (field
    // 4) and its start time (field 22). Processes are matched by comm, not by their exe's file
    // name: Claude Code's native exe is a file named after its version
    // (~/.local/share/claude/versions/2.1.353) whose comm is "claude". Seen live on Linux:
    // Claude Code runs a hook as "/bin/sh -c <command>" (so: hook -> sh -> claude); Codex runs
    // it directly (hook -> codex), its npm install with no node process in between, and with
    // no app-server daemon in either the TUI or "codex exec" (Codex 0.174). The daemon check
    // stays for later versions.

    // Processes by id: parent and comm. Parents and ExeNames read all of /proc, and only when
    // asked (Codex's elimination); the ancestor walk reads just the chain above the hook.
    class ProcessSnapshot
    {
        Dictionary<int, int> parents;
        Dictionary<int, string> exeNames;

        public Dictionary<int, int> Parents { get { Load(); return parents; } }
        public Dictionary<int, string> ExeNames { get { Load(); return exeNames; } }

        public static ProcessSnapshot Take()
        {
            return Directory.Exists("/proc/self") ? new ProcessSnapshot() : null;
        }

        void Load()
        {
            if (parents != null) return;
            parents = new Dictionary<int, int>();
            exeNames = new Dictionary<int, string>();
            foreach (string dir in Directory.EnumerateDirectories("/proc"))
            {
                int pid;
                if (!int.TryParse(Path.GetFileName(dir), out pid)) continue;
                string comm;
                int parent;
                long ticks;
                if (!ReadProcStat(pid, out comm, out parent, out ticks)) continue;   // ended meanwhile
                parents[pid] = parent;
                exeNames[pid] = comm;
            }
        }

        // The first process up the parent chain with one of the names, or 0.
        public int NearestAncestor(HashSet<string> names)
        {
            int current = Environment.ProcessId;
            for (int depth = 0; depth < 10; depth++)
            {
                string comm;
                int parent;
                long ticks;
                if (!ReadProcStat(current, out comm, out parent, out ticks) || parent == 0) return 0;
                int grandparent;
                if (ReadProcStat(parent, out comm, out grandparent, out ticks) && names.Contains(comm)) return parent;
                current = parent;
            }
            return 0;
        }
    }

    // One process's comm, parent id and start time (in clock ticks after boot), from
    // "pid (comm) state ppid ... starttime ...". The comm can hold spaces and brackets, so the
    // fields after it are counted from the last ')'.
    static bool ReadProcStat(int pid, out string comm, out int parent, out long startTicks)
    {
        comm = "";
        parent = 0;
        startTicks = 0;
        string stat;
        try { stat = File.ReadAllText("/proc/" + pid + "/stat"); }
        catch { return false; }   // no such process (any more)
        int open = stat.IndexOf('(');
        int close = stat.LastIndexOf(')');
        if (open < 0 || close < open) return false;
        comm = stat.Substring(open + 1, close - open - 1);
        // fields[0] is field 3 (state), so field N is fields[N - 3].
        string[] fields = stat.Substring(close + 1).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        return fields.Length >= 20
            && int.TryParse(fields[1], out parent)
            && long.TryParse(fields[19], out startTicks);
    }

    // The full path of a process's exe ("" if it can't be read, e.g. another user's).
    static string ExePath(int pid)
    {
        try
        {
            string target = new FileInfo("/proc/" + pid + "/exe").LinkTarget;
            return target ?? "";
        }
        catch
        {
            return "";
        }
    }

    static bool TryGetStartTime(int pid, out DateTime startedUtc)
    {
        startedUtc = DateTime.MinValue;
        string comm;
        int parent;
        long ticks;
        if (!ReadProcStat(pid, out comm, out parent, out ticks)) return false;
        return TryStartTimeFromTicks(ticks, out startedUtc);
    }

    // A process's start time from its /proc/<pid>/stat field 22: boot time ("btime" in
    // /proc/stat, whole seconds since 1970, UTC) + ticks / CLK_TCK. The only place this is
    // worked out, so every event of a session gets the very same text for the same process.
    // Precision is one clock tick (10 ms at the usual CLK_TCK of 100). Linux also reuses ids.
    static long bootTimeSeconds = -1;
    static long clockTicksPerSecond;

    static bool TryStartTimeFromTicks(long startTicks, out DateTime startedUtc)
    {
        startedUtc = DateTime.MinValue;
        if (bootTimeSeconds < 0)
        {
            bootTimeSeconds = 0;
            try
            {
                foreach (string line in File.ReadAllLines("/proc/stat"))
                {
                    if (!line.StartsWith("btime ")) continue;
                    long.TryParse(line.Substring(6).Trim(), out bootTimeSeconds);
                    break;
                }
            }
            catch { }
            try { clockTicksPerSecond = sysconf(SC_CLK_TCK); }
            catch { clockTicksPerSecond = 0; }   // libc not found: use the usual value
            if (clockTicksPerSecond <= 0) clockTicksPerSecond = 100;
        }
        if (bootTimeSeconds <= 0 || startTicks < 0) return false;
        startedUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            .AddTicks(bootTimeSeconds * TimeSpan.TicksPerSecond + startTicks * TimeSpan.TicksPerSecond / clockTicksPerSecond);
        return true;
    }

    const int SC_CLK_TCK = 2;   // sysconf's name for the clock-tick rate (Linux, glibc and musl)

    // The start of a process found above, in clock ticks after boot, read again and checked
    // against the start time found then (the same boot time is used for both), so a process
    // that ended and gave its id to another in between gives nothing.
    static bool TryGetStartTicks(int pid, DateTime startedUtc, out long ticks)
    {
        string comm;
        int parent;
        DateTime again;
        return ReadProcStat(pid, out comm, out parent, out ticks)
            && TryStartTimeFromTicks(ticks, out again) && again == startedUtc;
    }

    // This boot's id, new at every boot: "" if it can't be read.
    static string BootId()
    {
        try { return File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(); }
        catch { return ""; }
    }

    // Which process a pid was, as text to compare: "ticks:<start ticks>:<boot id>" when known.
    // Its start time (agent_started_at) is worked out from the boot time, which moves when the
    // clock is stepped, so that is only used for files from before the hook wrote the other two.

    // For a running process found above; "" if it can't be read.
    static string TicksStart(int pid, DateTime startedUtc)
    {
        long ticks;
        string bootId = BootId();
        if (bootId.Length == 0 || !TryGetStartTicks(pid, startedUtc, out ticks)) return "";
        return "ticks:" + ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + bootId;
    }

    // For the process a state file names; its agent_started_at when it lacks the two fields.
    static string StoredStart(Dictionary<string, object> stored)
    {
        object ticks;
        string bootId = GetString(stored, "agent_boot_id");
        if (bootId.Length > 0 && stored.TryGetValue("agent_start_ticks", out ticks) && (ticks is int || ticks is long))
            return "ticks:" + Convert.ToString(ticks, System.Globalization.CultureInfo.InvariantCulture) + ":" + bootId;
        return GetString(stored, "agent_started_at");
    }

    // Whether a stored start (either form) is that of this running process.
    static bool IsStart(string stored, int pid, DateTime startedUtc)
    {
        return stored == (stored.StartsWith("ticks:", StringComparison.Ordinal)
            ? TicksStart(pid, startedUtc) : FormatStart(startedUtc));
    }

    [DllImport("libc", EntryPoint = "sysconf")]
    static extern long sysconf(int name);
#else
    // One snapshot of every process: id -> parent id and exe name (no paths, no details).
    class ProcessSnapshot
    {
        public Dictionary<int, int> Parents = new Dictionary<int, int>();
        public Dictionary<int, string> ExeNames = new Dictionary<int, string>();

        public static ProcessSnapshot Take()
        {
            IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snapshot == INVALID_HANDLE_VALUE) return null;
            var snap = new ProcessSnapshot();
            try
            {
                var entry = new PROCESSENTRY32W();
                entry.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));
                bool more = Process32FirstW(snapshot, ref entry);
                while (more)
                {
                    snap.Parents[(int)entry.th32ProcessID] = (int)entry.th32ParentProcessID;
                    snap.ExeNames[(int)entry.th32ProcessID] = entry.szExeFile;
                    more = Process32NextW(snapshot, ref entry);
                }
            }
            finally
            {
                CloseHandle(snapshot);
            }
            return snap;
        }

        // The first process up the parent chain with one of the names, or 0.
        public int NearestAncestor(HashSet<string> names)
        {
            int current = System.Diagnostics.Process.GetCurrentProcess().Id;
            for (int depth = 0; depth < 10; depth++)
            {
                int parent;
                if (!Parents.TryGetValue(current, out parent) || parent == 0) return 0;
                string name;
                if (ExeNames.TryGetValue(parent, out name) && names.Contains(name)) return parent;
                current = parent;
            }
            return 0;
        }
    }

    // The full path of a process's exe ("" if Windows won't say).
    static string ExePath(int pid)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(handle, 0, sb, ref size) ? sb.ToString(0, size) : "";
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);

    static bool TryGetStartTime(int pid, out DateTime startedUtc)
    {
        startedUtc = DateTime.MinValue;
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return false;
        try
        {
            long created, exited, kernel, user;
            if (!GetProcessTimes(handle, out created, out exited, out kernel, out user)) return false;
            startedUtc = DateTime.FromFileTimeUtc(created);
            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    const uint TH32CS_SNAPPROCESS = 0x2;
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll")]
    static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit,
                                       out long kernel, out long user);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
#endif

    // The action for StopFailure. Claude Code's own error text when it gives one
    // (last_assistant_message, e.g. "API Error: Connection lost mid-response..."), as
    // "API error: ..."; otherwise a short text for the error type. This is Claude Code's error
    // message, not the transcript or a prompt.
    static string ErrorAction(Dictionary<string, object> evt)
    {
        string text = LimitText(GetString(evt, "last_assistant_message"), 200);
        const string prefix = "API Error:";
        if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            text = text.Substring(prefix.Length).Trim();
        if (text.Length > 0)
            return "API error: " + text;

        switch (GetString(evt, "error"))
        {
            case "rate_limit":            return "API error: rate limit reached";
            case "server_error":          return "API error: server overloaded";
            case "max_output_tokens":     return "API error: response too long";
            case "authentication_failed":
            case "oauth_org_not_allowed":
            case "account_on_hold":
            case "billing_error":
            case "cloud_credential_error": return "API error: account or sign-in problem";
            default:                      return "API error";
        }
    }

    // The action for a failed Codex model call or an Antigravity Stop on an error: "API error: "
    // + the agent's error text when it gives one (as text, or as an object with a "message"),
    // else just "API error".
    static string AgentErrorAction(Dictionary<string, object> evt)
    {
        object error;
        string text = "";
        if (evt.TryGetValue("error", out error))
        {
            if (error is string) text = (string)error;
            else if (error is Dictionary<string, object>) text = GetString((Dictionary<string, object>)error, "message");
        }
        // A URL in it is long and says little, and pushes the cause past the cut (seen live, agy
        // 1.6.4: 'request failed: Post "https://.../v1internal:streamGenerateContent?alt=sse": Bad
        // Gateway'), so it goes, quoted as there or in brackets: 'request failed: Post: Bad Gateway'.
        text = Regex.Replace(text, @"\s*(""https?://[^""]*""|\(https?://[^)]*\))", "");
        text = LimitText(text, 200);
        return text.Length > 0 ? "API error: " + text : "API error";
    }

    // ------------------------------------------------------------ small helpers

    // A value from the old file under its name, or under the name older versions used.
    static object CarryValue(Dictionary<string, object> old, string key, string oldKey)
    {
        if (old == null) return null;
        if (old.ContainsKey(key)) return old[key];
        return old.ContainsKey(oldKey) ? old[oldKey] : null;
    }

    // Safe read of a text field from parsed JSON: "" when missing or not text.
    static string GetString(Dictionary<string, object> dict, string key)
    {
        object value;
        if (dict != null && dict.TryGetValue(key, out value) && value is string) return (string)value;
        return "";
    }

    // The first text in a list field (e.g. workspacePaths), "" when there is none.
    static string FirstText(Dictionary<string, object> dict, string key)
    {
        object value;
        if (dict == null || !dict.TryGetValue(key, out value)) return "";
        var items = value as System.Collections.IEnumerable;
        if (items == null || value is string) return "";
        foreach (object item in items)
        {
            string text = item as string;
            if (!string.IsNullOrEmpty(text)) return text;
        }
        return "";
    }

    // A whole number from the event, or the fallback when missing or not a number.
    static int GetInt(Dictionary<string, object> dict, string key, int fallback)
    {
        object value;
        if (dict == null || !dict.TryGetValue(key, out value)) return fallback;
        if (value is int) return (int)value;
        if (value is long) return (long)value > int.MaxValue ? int.MaxValue : (int)(long)value;
        return fallback;
    }

    // Seconds from a time the hook wrote (updated_at) until now; very many when it can't be read.
    static double SecondsSince(string utc)
    {
        DateTime then;
        if (!DateTime.TryParse(utc, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out then))
            return double.MaxValue;
        return (DateTime.UtcNow - then).TotalSeconds;
    }

    // A true/false from the event, or the fallback when missing or not true/false.
    static bool GetBool(Dictionary<string, object> dict, string key, bool fallback)
    {
        object value;
        if (dict != null && dict.TryGetValue(key, out value) && value is bool) return (bool)value;
        return fallback;
    }

    // A whole number from the old file, 0 when missing or not a number.
    static int CarryInt(Dictionary<string, object> old, string key)
    {
        object value;
        if (old == null || !old.TryGetValue(key, out value) || value == null) return 0;
        try { return Math.Max(0, Convert.ToInt32(value)); }
        catch { return 0; }
    }

    // A list of texts from the old file (JSON arrays arrive as object[]), empty when missing.
    static List<string> CarryList(Dictionary<string, object> old, string key)
    {
        var list = new List<string>();
        object value;
        if (old == null || !old.TryGetValue(key, out value)) return list;
        var items = value as System.Collections.IEnumerable;
        if (items == null || value is string) return list;
        foreach (object item in items)
        {
            string text = item as string;
            if (text != null && list.Count < MaxTurnFiles) list.Add(CutFile(text));
        }
        return list;
    }

    static string Carry(Dictionary<string, object> old, string key, string fallback)
    {
        string value = GetString(old, key);
        return value.Length > 0 ? value : fallback;
    }

    // Last part of a file or folder path, for either slash style.
    static string Leaf(string path)
    {
        string trimmed = path.TrimEnd('\\', '/');
        int i = trimmed.LastIndexOfAny(new[] { '\\', '/' });
        return i >= 0 ? trimmed.Substring(i + 1) : trimmed;
    }

    // Hides passwords, tokens and keys in the text about to be shown: the widget is on screen
    // all the time, also while the screen is shared. "curl -H 'Authorization: Bearer abc'"
    // becomes "curl -H 'Authorization: Bearer ***'". It goes by names and well-known key shapes,
    // so it is a safety net, not a guarantee. When unsure it hides: a harmless word shown as
    // *** costs little. Variables ($TOKEN, ${TOKEN}, $(command)) hold no secret and stay.
    // One expression rather than several, as building each costs time on every tool call.
    // The caller cuts the text first, so an odd one can't make the search slow.
    static string HideSecrets(string text)
    {
        const string notVariable = @"(?![""']?(?:\$[({]|\$env:|(?-i:\$[A-Z_][A-Z0-9_]*(?![A-Za-z0-9_]))|%[A-Z0-9_]+%))";
        // "in quotes", 'in quotes', \"in escaped quotes\" or a plain word. A quote followed by a
        // space is the end of something (grep "password=" file), not the start of a value.
        const string value = notVariable
            + @"(?:\\?""(?!\s)[^""]+""?|'(?!\s)[^']+'?|[^\s""'&;|]+)";
        const string name = @"(?:password|passwd|passphrase|mysql_pwd|secret|token|credentials?"
            + @"|(?:api|access|private|account|auth)[-_]?key)";
        const string pattern =
            // Authorization: Bearer abc
            @"(?<keep>authorization[\\""']{0,2}\s*[:=]\s*[""']?(?>(?:(?:bearer|basic|token|digest|apikey)\s+)?))"
                + notVariable + @"[^\s""']+"
            // Bearer abc123 on its own, but not "bearer authentication"
            + @"|(?<keep>\bbearer\s+)(?=[^\s""']*[0-9]|[^\s""']{20})" + notVariable + @"[^\s""']+"
            // --password abc, -Token abc
            + @"|(?<keep>(?<![^\s""'])--?[a-z0-9-]*?" + name + @"(?!-stdin|-file)(?:-[a-z0-9-]*)?\s+)(?!-)" + value
            // DB_PASSWORD=abc, "api_key": "abc", secretKey=abc
            + @"|(?<keep>" + name + @"(?:key|[-_][a-z0-9_-]*)?[\\""']{0,2}\s*[=:]+\s*)" + value
            // curl -u user:abc, sshpass -p abc
            + @"|(?<keep>(?<!\S)(?:-u|--user|--proxy-user)[\s=]+[""']?[^\s:""']+:)" + notVariable + @"[^\s""']+"
            + @"|(?<keep>\bsshpass\s+-p\s*)" + value
            // https://user:abc@host, https://abc@host, ?key=abc
            + @"|(?<keep>://[^\s/:@""']*:)" + notVariable + @"[^\s/@""']+(?=@)"
            + @"|(?<keep>://)[^\s/:@""']{20,}(?=@)"
            + @"|(?<keep>[?&](?:key|sig|signature|auth|x-amz-signature)=)" + value
            // Keys known by how they start: OpenAI, Anthropic, Stripe, GitHub, GitLab, Slack,
            // npm, Hugging Face, Google, AWS; and JSON web tokens.
            + @"|(?-i:(?<![A-Za-z0-9])(?:sk-|[srp]k_live_|[srp]k_test_|gh[pousr]_|github_pat_|glpat-"
                + @"|xox[abeoprs]-|npm_|hf_|AIza|AKIA|ASIA|ya29\.)(?=[A-Za-z0-9_.-]*[0-9])[A-Za-z0-9_.-]{16,})"
            + @"|(?-i:(?<![A-Za-z0-9])eyJ[A-Za-z0-9_-]{10,}(?:\.[A-Za-z0-9_-]+)*)";
        return Regex.Replace(text, pattern, "${keep}***", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    // First non-empty line, whitespace collapsed, cut with an ellipsis if too long.
    static string LimitText(string text, int max)
    {
        string line = "";
        foreach (string l in text.Split('\n'))
        {
            if (l.Trim().Length > 0) { line = l; break; }
        }
        line = Regex.Replace(line, @"\s+", " ").Trim();
        if (line.Length > max) line = line.Substring(0, max - 1).TrimEnd() + Ellipsis;
        return line;
    }
}
#if AGENTLINE_LINUX

// ------------------------------------------------------------ Linux build only
//
// The Linux build (hooks/linux/agentline-hook.csproj: .NET 10, compiled ahead of time to one
// native file) has no System.Web.Extensions, so this stands in for the one class the hook uses
// from it, with the same members and the same results: a JSON object is read as
// Dictionary<string, object>, an array as object[], text as string, true/false as bool, null
// as null, and a number as int when it fits, else long, else decimal, else double (as
// JavaScriptSerializer.DeserializeObject does). Writing accepts those same types, plus any
// list (List<string> for turn_files). Built on System.Text.Json's reader and writer, which
// need no reflection, so ahead-of-time compiling keeps everything they use.
// The Windows build never defines AGENTLINE_LINUX and still uses the real class.
namespace System.Web.Script.Serialization
{
    using System.Collections;
    using System.Text.Encodings.Web;
    using System.Text.Json;

    class JavaScriptSerializer
    {
        public JavaScriptSerializer()
        {
            MaxJsonLength = 2097152;   // JavaScriptSerializer's default
            RecursionLimit = 100;      // likewise
        }

        public int MaxJsonLength { get; set; }
        public int RecursionLimit { get; set; }

        public object DeserializeObject(string input)
        {
            if (input == null) throw new ArgumentNullException("input");
            if (input.Length > MaxJsonLength) throw new ArgumentException("JSON text is longer than MaxJsonLength.");
            var options = new JsonReaderOptions();
            options.MaxDepth = RecursionLimit;
            try
            {
                var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(input), options);
                if (!reader.Read()) throw new ArgumentException("No JSON value.");
                object value = ReadValue(ref reader);
                if (reader.Read()) throw new ArgumentException("Text after the JSON value.");
                return value;
            }
            catch (JsonException e)
            {
                throw new ArgumentException("Invalid JSON: " + e.Message, e);   // what the real class throws
            }
        }

        static object ReadValue(ref Utf8JsonReader reader)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    var dict = new Dictionary<string, object>();
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                    {
                        string name = ReadString(ref reader);
                        reader.Read();
                        dict[name] = ReadValue(ref reader);   // a repeated name: the last one wins
                    }
                    return dict;
                case JsonTokenType.StartArray:
                    var list = new List<object>();
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                        list.Add(ReadValue(ref reader));
                    return list.ToArray();
                case JsonTokenType.String:
                    return ReadString(ref reader);
                case JsonTokenType.Number:
                    int i;
                    long l;
                    decimal m;
                    if (reader.TryGetInt32(out i)) return i;
                    if (reader.TryGetInt64(out l)) return l;
                    if (reader.TryGetDecimal(out m)) return m;
                    return reader.GetDouble();
                case JsonTokenType.True:
                    return true;
                case JsonTokenType.False:
                    return false;
                case JsonTokenType.Null:
                    return null;
            }
            throw new ArgumentException("Unexpected JSON token " + reader.TokenType + ".");
        }

        // System.Text.Json refuses text holding half of a UTF-16 pair (e.g. "\ud800"), which the
        // real class would read. Rather than drop the whole event, such a value becomes U+FFFD;
        // the hook never needs one (they could only come from file contents in tool input).
        static string ReadString(ref Utf8JsonReader reader)
        {
            try { return reader.GetString(); }
            catch (InvalidOperationException) { return "\uFFFD"; }
        }

        public string Serialize(object obj)
        {
            var options = new JsonWriterOptions();
            // Leaves non-English text as it is (the real class does too), escaping only what
            // JSON requires. The real class also escapes < > & and ' as \u003c etc.; any JSON
            // reader reads both forms the same.
            options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
            options.MaxDepth = RecursionLimit;
            using (var stream = new MemoryStream())
            {
                using (var writer = new Utf8JsonWriter(stream, options))
                {
                    WriteValue(writer, obj);
                }
                string text = Encoding.UTF8.GetString(stream.ToArray());
                if (text.Length > MaxJsonLength) throw new InvalidOperationException("JSON text is longer than MaxJsonLength.");
                return text;
            }
        }

        static void WriteValue(Utf8JsonWriter writer, object value)
        {
            if (value == null) { writer.WriteNullValue(); return; }
            string text = value as string;
            if (text != null) { writer.WriteStringValue(WholePairs(text)); return; }
            if (value is bool) { writer.WriteBooleanValue((bool)value); return; }
            if (value is int) { writer.WriteNumberValue((int)value); return; }
            if (value is long) { writer.WriteNumberValue((long)value); return; }
            if (value is decimal) { writer.WriteNumberValue((decimal)value); return; }
            if (value is double) { writer.WriteNumberValue((double)value); return; }
            var dict = value as IDictionary<string, object>;
            if (dict != null)
            {
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object> pair in dict)
                {
                    writer.WritePropertyName(WholePairs(pair.Key));
                    WriteValue(writer, pair.Value);
                }
                writer.WriteEndObject();
                return;
            }
            var items = value as IEnumerable;
            if (items != null)
            {
                writer.WriteStartArray();
                foreach (object item in items) WriteValue(writer, item);
                writer.WriteEndArray();
                return;
            }
            // The hook writes only the types above; anything else is a mistake in this file.
            throw new InvalidOperationException("Cannot write " + value.GetType().Name + " as JSON.");
        }

        // The writer refuses half of a UTF-16 pair, too; such a character becomes U+FFFD.
        static string WholePairs(string text)
        {
            StringBuilder sb = null;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool whole = !char.IsSurrogate(c)
                    || (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    || (char.IsLowSurrogate(c) && i > 0 && char.IsHighSurrogate(text[i - 1]));
                if (whole && sb == null) continue;
                if (sb == null) sb = new StringBuilder(text, 0, i, text.Length);
                sb.Append(whole ? c : '\uFFFD');
            }
            return sb == null ? text : sb.ToString();
        }
    }
}
#endif
