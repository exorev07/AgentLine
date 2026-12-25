using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentLine;

/// <summary>
/// Click-to-focus for sessions running inside herdr, which comes in two forms:
/// <list type="bullet">
/// <item>herdr, the terminal multiplexer (herdr.exe): the agent is a child of herdr's background
/// server, and the herdr screen the user sees is a separate herdr.exe (a client) in a terminal.</item>
/// <item>herdr-app, the desktop app: the agent is a child of herdr-core.exe (the app's terminal
/// keeper, also run as hc), and the window is herdr-app.exe's.</item>
/// </list>
/// Either way the agent's own console and parents lead to no useful window, so TerminalWindow
/// brings up herdr's window instead, and this asks herdr, through its own command line, which
/// pane or terminal holds the agent's process and to show it, and (before a notification) which
/// tab is showing. Asks herdr only for its panes, tabs and their process ids; reads nothing they show.
/// </summary>
public static class Herdr
{
    public enum Kind { Terminal, App }

    private const string TerminalExe = "herdr.exe";
    private const string CoreExe = "herdr-core.exe";
    private const string AppExe = "herdr-app.exe";
    private const int MaxDepth = 8;

    // Each herdr command normally answers in ~50 ms. A busy or hung server must not keep a
    // background thread waiting long, nor leave the process behind.
    private const int CommandTimeoutMs = 3000;

    // Only ids of the shapes herdr uses are passed on: panes w1:p2, tabs w1:t1, herdr-core
    // terminals t7 or t1b (a sub-agent).
    private static readonly Regex PaneId = new(@"^w\d+:p\d+$");
    private static readonly Regex TabId = new(@"^w\d+:t\d+$");
    private static readonly Regex TerminalId = new(@"^t[0-9a-z]+$");

    /// <summary>
    /// The herdr server an agent runs under (herdr.exe or herdr-core.exe), the pane's shell (the
    /// server's child the agent descends from), and the server's file, to run its commands with.
    /// </summary>
    public sealed record Server(Kind Kind, int Pid, int ShellPid, string ExePath);

    /// <summary>
    /// The herdr server <paramref name="agentPid"/> runs under: its nearest ancestor named
    /// herdr.exe or herdr-core.exe, or null if it has none (not in herdr).
    /// </summary>
    public static Server? ServerOf(int agentPid, Dictionary<int, (int Parent, string Name)> processes)
    {
        int child = agentPid;
        DateTime? childStarted = TerminalWindow.StartTime(child);
        for (int depth = 0; depth < MaxDepth; depth++)
        {
            if (!processes.TryGetValue(child, out var info) || info.Parent == 0)
                return null;
            int parent = info.Parent;
            if (!processes.TryGetValue(parent, out var parentInfo))
                return null;
            // Windows reuses process ids: a "parent" that started after its child is an
            // unrelated process that got the id of one that has gone.
            DateTime? parentStarted = TerminalWindow.StartTime(parent);
            if (parentStarted == null || childStarted == null || parentStarted > childStarted)
                return null;

            Kind? kind = Is(parentInfo.Name, TerminalExe) ? Kind.Terminal
                : Is(parentInfo.Name, CoreExe) ? Kind.App
                : null;
            if (kind != null)
            {
                // Run herdr from the server's own file: always there, and the same version as
                // the server, so it speaks its protocol. Never a path taken from a state file.
                string? exe = ImagePath(parent);
                return exe == null ? null : new Server(kind.Value, parent, child, exe);
            }
            child = parent;
            childStarted = parentStarted;
        }
        return null;
    }

    /// <summary>
    /// The processes whose window shows herdr: for herdr in a terminal, the herdr.exe clients
    /// (one per herdr screen open), those showing the server's session first; for herdr-app,
    /// the app. <paramref name="unsure"/>: herdr screens of more than one session are open and
    /// it isn't known yet which session the server runs, so the first may be another session's.
    /// </summary>
    public static List<int> WindowProcesses(Server server, Dictionary<int, (int Parent, string Name)> processes,
        out bool unsure)
    {
        unsure = false;
        if (server.Kind == Kind.App)
            return processes.Where(p => Is(p.Value.Name, AppExe)).Select(p => p.Key).ToList();

        // Each client's session, from its command line. Other herdr.exe processes (herdr
        // commands such as AgentLine's own) have no window of their own, so it doesn't matter
        // what they count as; servers are left out.
        var clients = new List<(int Pid, string? Session)>();
        foreach (var p in processes)
        {
            if (p.Key == server.Pid || !Is(p.Value.Name, TerminalExe))
                continue;
            (bool isServer, string? session) = ClientSession(p.Key) ?? (false, UnknownSession);
            if (!isServer)
                clients.Add((p.Key, session));
        }

        // Which session the server runs. herdr starts each session's server as a child of the
        // first herdr screen opened for it (seen with herdr 0.9.5): while that one is open its
        // command line tells, and it's remembered for after it closes. herdr's own answers in
        // FocusPane and IsShowing are remembered too.
        if (!KnownSession(server, out string? serverSession)
            && processes.TryGetValue(server.Pid, out var info)
            && clients.FirstOrDefault(c => c.Pid == info.Parent) is var (parent, parentSession) && parent != 0)
        {
            // Windows reuses process ids: the parent must have started before the server.
            DateTime? parentStarted = TerminalWindow.StartTime(parent);
            DateTime? serverStarted = TerminalWindow.StartTime(server.Pid);
            if (parentStarted != null && serverStarted != null && parentStarted <= serverStarted)
            {
                Remember(server, parentSession);
            }
        }

        if (KnownSession(server, out serverSession))
            return clients.OrderByDescending(c => SameSession(c.Session, serverSession)).Select(c => c.Pid).ToList();
        unsure = clients.Select(c => c.Session?.ToLowerInvariant()).Distinct().Count() > 1;
        return clients.Select(c => c.Pid).ToList();
    }

    public static List<int> WindowProcesses(Server server, Dictionary<int, (int Parent, string Name)> processes) =>
        WindowProcesses(server, processes, out _);

    // ---- which session each herdr server runs ----

    // Server process id -> (its start time, against reused ids; its session, null = default).
    private static readonly Dictionary<int, (DateTime Started, string? Session)> ServerSessions = new();

    private static void Remember(Server server, string? session)
    {
        if (server.Kind != Kind.Terminal || TerminalWindow.StartTime(server.Pid) is not DateTime started)
            return;
        lock (ServerSessions)
        {
            // Forget servers that have gone (their ids may come back as other processes).
            foreach (int pid in ServerSessions.Keys.Where(pid => TerminalWindow.StartTime(pid) != ServerSessions[pid].Started).ToList())
                ServerSessions.Remove(pid);
            ServerSessions[server.Pid] = (started, session);
        }
    }

    private static bool KnownSession(Server server, out string? session)
    {
        session = null;
        lock (ServerSessions)
        {
            if (!ServerSessions.TryGetValue(server.Pid, out var known)
                || TerminalWindow.StartTime(server.Pid) != known.Started)
                return false;
            session = known.Session;
            return true;
        }
    }

    // A client whose session isn't known (its command line couldn't be read, or it shows
    // another computer's herdr): no herdr session name can contain this.
    private const string UnknownSession = "\0";

    // Sessions are folders on Windows, so names compare without case.
    private static bool SameSession(string? a, string? b) =>
        a == null ? b == null : b != null && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What a herdr.exe process runs, from its command line: a server, or a client (herdr's screen,
    /// or a herdr command) of the session it names: `--session X`, `session attach X`, else the
    /// default session (null). Null if its command line can't be read. (The server's own command
    /// line names no session: herdr passes that on otherwise.)
    /// </summary>
    private static (bool IsServer, string? Session)? ClientSession(int pid)
    {
        if (CommandLine(pid) is not string line)
            return null;
        string[] args = SplitArgs(line);
        string? session = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--session" && i + 1 < args.Length)
                session = args[++i];
            else if (args[i].StartsWith("--session="))
                session = args[i]["--session=".Length..];
            else if (args[i] is "--remote" or "--machine")
                return (false, UnknownSession);
            else if (args[i] == "session" && i + 2 < args.Length && args[i + 1] == "attach")
                return (false, args[i + 2] == "default" ? null : args[i + 2]);
            else if (args[i] == "server" && i == args.Length - 1)
                return (true, null);
            else if (!args[i].StartsWith('-'))
                break;   // a command (pane list, tab focus...): the options come before it
        }
        return (false, session == "default" ? null : session);
    }

    /// <summary>
    /// Switches herdr to the pane the agent runs in. Slow (it runs herdr several times), so
    /// call it off the UI thread. Does nothing if the pane can't be found.
    /// </summary>
    public static void FocusPane(Server server, int agentPid, Dictionary<int, (int Parent, string Name)> processes)
    {
        try
        {
            if (server.Kind == Kind.Terminal)
                FocusHerdrPane(server, agentPid);
            else
                FocusAppTerminal(server, agentPid, processes);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException
            or FormatException)
        {
            // An answer in a shape this version doesn't know: leave herdr as it is.
        }
    }

    /// <summary>
    /// Whether herdr is showing the agent's pane: true if it's in the tab on screen, false if
    /// it's in another tab or space, null if herdr couldn't tell. herdr's window shows one tab
    /// at a time, so its window being in front doesn't mean the user sees this session. Slow
    /// (it runs herdr several times), so call it off the UI thread.
    /// </summary>
    public static bool? IsShowing(Server server, int agentPid, Dictionary<int, (int Parent, string Name)> processes)
    {
        try
        {
            return server.Kind == Kind.Terminal
                ? HerdrPaneShowing(server, agentPid)
                : AppTerminalShowing(server, agentPid, processes);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException
            or FormatException)
        {
            return null;   // an answer in a shape this version doesn't know
        }
    }

    // ---- herdr in a terminal ----

    // herdr marks a tab "focused" only while it's the one on screen: the selected tab of the
    // selected workspace (checked with herdr 0.9.5).
    private static bool? HerdrPaneShowing(Server server, int agentPid)
    {
        foreach (string? session in RunningSessions(server.ExePath))
        {
            if (FindPane(server, session, agentPid) is not var (_, tab))
                continue;
            Remember(server, session);
            if (tab == null)
                return null;
            using JsonDocument? doc = Run(server.ExePath, WithSession(session, "tab", "list"));
            if (doc == null || !doc.RootElement.TryGetProperty("result", out JsonElement result)
                || !result.TryGetProperty("tabs", out JsonElement tabs))
                return null;
            foreach (JsonElement t in tabs.EnumerateArray())
            {
                if (Text(t, "tab_id") == tab)
                    return IsTrue(t, "focused");
            }
            return null;
        }
        return null;
    }

    private static void FocusHerdrPane(Server server, int agentPid)
    {
        foreach (string? session in RunningSessions(server.ExePath))
        {
            if (FindPane(server, session, agentPid) is not var (pane, tab))
                continue;
            Remember(server, session);
            // agent focus switches workspace, tab and pane at once, but only to a pane where
            // herdr recognised the agent; tab focus is the fallback (the right tab, though in a
            // split tab not necessarily the right pane).
            if (Run(server.ExePath, WithSession(session, "agent", "focus", pane)) == null && tab != null)
                Run(server.ExePath, WithSession(session, "tab", "focus", tab));
            return;
        }
    }

    // Names of the running herdr sessions; null stands for the default one, which needs no
    // --session (herdr finds it on its own).
    private static List<string?> RunningSessions(string exe)
    {
        var result = new List<string?>();
        using JsonDocument? doc = Run(exe, ["session", "list", "--json"]);
        if (doc == null || !doc.RootElement.TryGetProperty("sessions", out JsonElement sessions))
            return result;
        foreach (JsonElement s in sessions.EnumerateArray())
        {
            if (!IsTrue(s, "running"))
                continue;
            string? name = Text(s, "name");
            if (IsTrue(s, "default"))
                result.Add(null);
            else if (!string.IsNullOrEmpty(name))
                result.Add(name);
        }
        return result;
    }

    // The pane (and its tab) whose shell is the agent's, or whose running programs include the
    // agent. herdr lists panes without their processes, so this asks pane by pane, panes with a
    // recognised agent first.
    private static (string Pane, string? Tab)? FindPane(Server server, string? session, int agentPid)
    {
        using JsonDocument? doc = Run(server.ExePath, WithSession(session, "pane", "list"));
        if (doc == null || !doc.RootElement.TryGetProperty("result", out JsonElement result)
            || !result.TryGetProperty("panes", out JsonElement panes))
            return null;

        var candidates = new List<(string Pane, string? Tab, bool HasAgent)>();
        foreach (JsonElement p in panes.EnumerateArray())
        {
            string? pane = Text(p, "pane_id");
            if (pane == null || !PaneId.IsMatch(pane))
                continue;
            string? tab = Text(p, "tab_id");
            candidates.Add((pane, tab != null && TabId.IsMatch(tab) ? tab : null, Text(p, "agent") != null));
        }

        foreach (var c in candidates.OrderByDescending(c => c.HasAgent))
        {
            using JsonDocument? info = Run(server.ExePath, WithSession(session, "pane", "process-info", "--pane", c.Pane));
            if (info == null || !info.RootElement.TryGetProperty("result", out JsonElement r)
                || !r.TryGetProperty("process_info", out JsonElement pi))
                continue;
            if (Number(pi, "shell_pid") == server.ShellPid || ForegroundHas(pi, "foreground_processes", agentPid))
                return (c.Pane, c.Tab);
        }
        return null;
    }

    private static string[] WithSession(string? session, params string[] args) =>
        session == null ? args : ["--session", session, .. args];

    // ---- herdr-app ----

    private static void FocusAppTerminal(Server server, int agentPid, Dictionary<int, (int Parent, string Name)> processes)
    {
        // herdr-app's commands go to the running app, run through its own file.
        string? app = WindowProcesses(server, processes).Select(ImagePath).FirstOrDefault(p => p != null);
        if (app == null || FindTerminal(server, agentPid) is not string terminal)
            return;
        // A sub-agent (an agent started from another one's terminal) usually has no pane of its
        // own: herdr-app lists it only under its parent. agent.focus answers ok for one but
        // shows nothing (herdr-app 2026-12); terminal.peek shows it over the current tab, with
        // herdr-app's own buttons to keep it as a tab or close the peek.
        if (HasPane(app, terminal) == false)
        {
            Run(app, ["do", "terminal.peek", "--terminal", terminal]);
            return;
        }
        // agent.focus shows an agent's terminal (its space, tab and pane); pane.focus also
        // works for a terminal herdr-app doesn't count as an agent.
        if (Run(app, ["do", "agent.focus", "--terminal", terminal]) == null)
            Run(app, ["do", "pane.focus", "--terminal", terminal]);
    }

    // Whether the terminal has a pane in one of herdr-app's tabs (its `ls` lists those under
    // each tab, sub-agents without a pane only by id under their parent); null if unknown.
    private static bool? HasPane(string app, string terminal)
    {
        using JsonDocument? doc = Run(app, ["ls"]);
        if (doc == null || !doc.RootElement.TryGetProperty("spaces", out JsonElement spaces))
            return null;
        foreach (JsonElement space in spaces.EnumerateArray())
        {
            if (!space.TryGetProperty("tabs", out JsonElement tabs))
                continue;
            foreach (JsonElement tab in tabs.EnumerateArray())
            {
                if (!tab.TryGetProperty("terminals", out JsonElement terminals))
                    continue;
                foreach (JsonElement t in terminals.EnumerateArray())
                {
                    if (Text(t, "terminal") == terminal && Text(t, "pane") != null)
                        return true;
                }
            }
        }
        return false;
    }

    // herdr-app's `ls` lists its spaces, their tabs and each tab's terminals, marking the space
    // on screen and each space's selected tab "active": the session shows if its terminal is
    // in the active tab of the active space (all of that tab's panes are on screen).
    private static bool? AppTerminalShowing(Server server, int agentPid, Dictionary<int, (int Parent, string Name)> processes)
    {
        string? app = WindowProcesses(server, processes).Select(ImagePath).FirstOrDefault(p => p != null);
        if (app == null || FindTerminal(server, agentPid) is not string terminal)
            return null;
        using JsonDocument? doc = Run(app, ["ls"]);
        if (doc == null || !doc.RootElement.TryGetProperty("spaces", out JsonElement spaces))
            return null;
        foreach (JsonElement space in spaces.EnumerateArray())
        {
            if (!IsTrue(space, "active") || !space.TryGetProperty("tabs", out JsonElement tabs))
                continue;
            foreach (JsonElement tab in tabs.EnumerateArray())
            {
                if (!IsTrue(tab, "active") || !tab.TryGetProperty("terminals", out JsonElement terminals))
                    continue;
                foreach (JsonElement t in terminals.EnumerateArray())
                {
                    if (Text(t, "terminal") == terminal)
                        return true;
                }
            }
        }
        return false;
    }

    // The herdr-core terminal whose shell is the agent's, or whose program is the agent. Its
    // list has no process ids, so this asks terminal by terminal, agents first.
    private static string? FindTerminal(Server server, int agentPid)
    {
        using JsonDocument? doc = Run(server.ExePath, ["ls", "--json"]);
        if (doc == null || !doc.RootElement.TryGetProperty("terminals", out JsonElement terminals))
            return null;

        var candidates = new List<(string Id, bool IsAgent)>();
        foreach (JsonElement t in terminals.EnumerateArray())
        {
            string? id = Text(t, "address");
            if (id == null || !TerminalId.IsMatch(id))
                continue;
            // "agent" names the agent (claude-code, codex), or the program's path for a plain shell.
            string agent = Text(t, "agent") ?? "";
            candidates.Add((id, agent.Length > 0 && !agent.Contains('\\') && !agent.Contains('/')));
        }

        foreach (var c in candidates.OrderByDescending(c => c.IsAgent))
        {
            using JsonDocument? info = Run(server.ExePath, ["get", c.Id, "--json"]);
            if (info == null)
                continue;
            JsonElement t = info.RootElement;
            if (Number(t, "pid") == server.ShellPid
                || (t.TryGetProperty("foreground", out JsonElement fg) && fg.ValueKind == JsonValueKind.Object
                    && Number(fg, "pid") == agentPid))
                return c.Id;
        }
        return null;
    }

    // ---- helpers ----

    private static bool Is(string name, string exe) => name.Equals(exe, StringComparison.OrdinalIgnoreCase);

    private static bool IsTrue(JsonElement e, string key) =>
        e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement e, string key) =>
        e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Number(JsonElement e, string key) =>
        e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : null;

    private static bool ForegroundHas(JsonElement e, string key, int pid)
    {
        if (!e.TryGetProperty(key, out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            return false;
        foreach (JsonElement proc in list.EnumerateArray())
        {
            if (Number(proc, "pid") == pid)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Runs a herdr program with the arguments and returns its JSON answer, or null if it failed
    /// (herdr reports errors with exit code 1), took too long or didn't answer in JSON.
    /// </summary>
    private static JsonDocument? Run(string exe, string[] args)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        // ArgumentList quotes each argument itself; nothing goes through a shell.
        foreach (string a in args)
            start.ArgumentList.Add(a);
        // If AgentLine itself was started from a herdr pane, it inherited that pane's HERDR_*
        // values (socket, pane), which would point herdr at that pane's session: drop them.
        foreach (string key in start.Environment.Keys.Where(k => k.StartsWith("HERDR_", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(key);

        try
        {
            using Process? p = Process.Start(start);
            if (p == null)
                return null;
            // Read both streams while waiting, so a full pipe can't stall herdr.
            Task<string> output = p.StandardOutput.ReadToEndAsync();
            Task<string> errors = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(CommandTimeoutMs))
            {
                try { p.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                return null;
            }
            if (p.ExitCode != 0)
                return null;
            return JsonDocument.Parse(output.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // The full path of a running process's file.
    private static string? ImagePath(int pid)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero)
            return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(handle, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// A running process's command line, as Task Manager shows it, or null. Asks Windows
    /// directly (NtQueryInformationProcess), which is quick, unlike WMI: this runs on the UI thread.
    /// </summary>
    private static string? CommandLine(int pid)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero)
            return null;
        try
        {
            // The first call gives the size needed. The answer is a UNICODE_STRING (length in
            // bytes, then a pointer to the text) with the text right after it in the same buffer.
            NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out int size);
            if (size <= 0 || size > 1 << 20)
                return null;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out _) != 0)
                    return null;
                int length = Marshal.ReadInt16(buffer) & 0xFFFF;
                IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text, length / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // A command line split into its arguments the way programs do it (quotes and all).
    private static string[] SplitArgs(string line)
    {
        if (line.Length == 0)
            return [];
        IntPtr argv = CommandLineToArgvW(line, out int count);
        if (argv == IntPtr.Zero)
            return [];
        try
        {
            var args = new string[count];
            for (int i = 0; i < count; i++)
                args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
            return args;
        }
        finally
        {
            LocalFree(argv);
        }
    }

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ProcessCommandLineInformation = 60;

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int size, out int returnSize);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);
}
