using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AgentLine;

/// <summary>
/// AgentLine on Linux. With no arguments it runs the app: the widget in the panel (through the
/// Generic Monitor plugin, see Genmon.cs), the tray icon with its menu, the hover panel,
/// notifications and the settings (Gui/). With arguments, a command:
///   agentline --install-hooks | --remove-hooks
///       Adds or removes AgentLine's entries in ~/.claude/settings.json and, when Codex or
///       Antigravity is installed, ~/.codex/hooks.json / ~/.gemini/config/hooks.json (HookSetup: backups, other hooks kept, a file that isn't
///       valid JSON left alone). Exit code 0, or 1 with the reason in error.log.
///   agentline status [--json | --genmon]
///       The sessions in the widget's order (SessionState.Ordered) with what the widget shows,
///       for status bars. Plain: the first session's line. --json: an object a Waybar custom
///       module reads as it is (text, tooltip, class, alt), plus every session in "sessions".
///       --genmon: what XFCE's Generic Monitor plugin shows (the panel widget).
///   agentline flyout | settings | --exit
///       Asks the running app to open (or close) its hover panel, to show its settings (starting
///       it when it isn't running: the applications menu's entry), or to quit.
///   agentline panel-widget add | remove
///       Puts the widget into the XFCE panel (a Generic Monitor plugin), or takes it out.
///   agentline --app-menu-entry on|off
///       The applications menu's AgentLine entry, which opens the settings.
///   agentline --start-at-login on|off
///       The autostart entry (~/.config/autostart/agentline.desktop).
///   agentline focus &lt;pid&gt; [--dry-run]
///       Brings the window of the process (or the nearest process above it that has one) to the
///       front, as clicking a session does; --dry-run only says which window. For tests.
///   agentline process-check &lt;pid&gt; [&lt;agent_started_at&gt;]
///       For tests: the process's start time as the hook writes it, or with a start time,
///       "running" / "not running" as the app decides it (ProcessCheck).
///   agentline process-check &lt;pid&gt; --ticks [&lt;agent_start_ticks&gt; &lt;agent_boot_id&gt;]
///       The same with the start in clock ticks and the boot id, which the app compares when
///       a state file has them: without them, prints both for the process.
///   agentline notification-body &lt;text&gt; [&lt;capability&gt; ...]
///       For tests: the text of a notification as sent to a service with those capabilities.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
                return Gui.Run();
            if (HookSetup.RunFromCommandLine(args) is int exitCode)
            {
                if (args.Contains("--install-hooks") && !File.Exists(HookSetup.HookExe))
                    Console.Error.WriteLine($"Note: the hooks run {HookSetup.HookExe}, which isn't there yet.");
                if (exitCode != 0)
                    Console.Error.WriteLine($"Some hook settings were left as they were; the reason is in {ErrorLog.Path}.");
                return exitCode;
            }
            if (Autostart.RunFromCommandLine(args) is int autostartCode)
                return autostartCode;
            if (PanelWidget.RunFromCommandLine(args) is int panelCode)
                return panelCode;
            if (AppMenuEntry.RunFromCommandLine(args) is int menuCode)
                return menuCode;
            switch (args[0])
            {
                case "status" when args.Contains("--genmon"):
                    Console.WriteLine(Genmon.Output(DateTimeOffset.UtcNow, Palette.Current, Genmon.PanelSize()));
                    return 0;
                case "status":
                    return Status(json: args.Contains("--json"));
                case "process-check" when args.Length >= 3 && args[2] == "--ticks" && int.TryParse(args[1], out int ticksPid):
                    return ProcessCheckTicksCommand(ticksPid, args.Length >= 5 ? args[3] : null, args.Length >= 5 ? args[4] : null);
                case "process-check" when args.Length >= 2 && int.TryParse(args[1], out int pid):
                    return ProcessCheckCommand(pid, args.Length >= 3 ? args[2] : null);
                case "notification-body" when args.Length >= 2:
                    Console.WriteLine(DesktopNotifications.Body(args[1], args.Skip(2)));
                    return 0;
                case "focus" when args.Length >= 2 && int.TryParse(args[1], out int focusPid):
                    return FocusCommand(focusPid, dryRun: args.Contains("--dry-run"));
                case "flyout" or "settings" or "--exit":
                    string command = args[0] == "--exit" ? "quit" : args[0];
                    if (Instance.Send(command))
                        return 0;
                    if (command == "settings")
                        return Gui.Run(openSettings: true);   // not running: start it, settings open
                    if (command != "quit")
                        Console.Error.WriteLine("AgentLine isn't running. Start it with: agentline");
                    return command == "quit" ? 0 : 1;
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Write("agentline " + string.Join(' ', args), ex);
            Console.Error.WriteLine($"Failed: {ex.Message}");
            return 1;
        }

        Console.Error.WriteLine("Usage: agentline [--install-hooks | --remove-hooks | status [--json | --genmon] | flyout | settings | --exit | --start-at-login on|off | --app-menu-entry on|off | panel-widget add|remove | focus <pid> [--dry-run]]");
        return 2;
    }

    private static int FocusCommand(int pid, bool dryRun)
    {
        SessionWindows windows = SessionWindows.Default();
        WindowInfo? w = windows.Find(pid);
        if (w == null)
        {
            Console.WriteLine("no window");
            return 1;
        }
        Console.WriteLine($"window 0x{w.Id:x} (process {w.Pid}): {w.Title}");
        return dryRun || windows.Activate(w.Id) ? 0 : 1;
    }

    // ---- status ----

    private static int Status(bool json)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        // A session whose agent has gone is left out; its file stays (only the app clears).
        List<SessionState> ordered = Sessions.Ordered(Sessions.Load(clearDead: false), now);
        int others = Sessions.Others(ordered);

        if (!json)
        {
            if (ordered.Count > 0)
                Console.WriteLine(Display.Line(ordered[0], now) + (others > 0 ? $"  +{others}" : ""));
            return 0;
        }

        var options = new JsonWriterOptions { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, options))
        {
            w.WriteStartObject();
            SessionState? first = ordered.FirstOrDefault();
            string firstState = first == null ? "none" : Display.StateName(first.GetDisplayState(now));
            w.WriteString("text", first == null ? "" : Display.Line(first, now) + (others > 0 ? $" +{others}" : ""));
            w.WriteString("tooltip", string.Join("\n", ordered.Select(s => s.AgentName + ": " + Display.Line(s, now))));
            w.WriteString("class", firstState);
            w.WriteString("alt", firstState);
            w.WriteNumber("others", others);
            w.WriteStartArray("sessions");
            foreach (SessionState s in ordered)
            {
                DisplayState state = s.GetDisplayState(now);
                w.WriteStartObject();
                w.WriteString("agent", s.Agent);
                w.WriteString("agent_name", s.AgentName);
                w.WriteString("session_id", s.SessionId);
                w.WriteString("state", Display.StateName(state));
                w.WriteString("action", s.ActionWithSummary());
                w.WriteString("project", s.Project);
                w.WriteString("model", ModelName.Shorten(s.Model));
                w.WriteString("model_id", s.Model);
                w.WriteString("time", Display.TimeFor(s, state, now));
                w.WriteBoolean("ready", s.IsReady);
                w.WriteString("cwd", s.Cwd);
                w.WriteString("mode", s.Mode ?? "");
                if (s.TurnToolCalls is int calls) w.WriteNumber("turn_tool_calls", calls);
                if (s.TurnFiles is { } files) w.WriteNumber("turn_files", files.Count);
                if (s.AgentPid is int pid) w.WriteNumber("agent_pid", pid);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        Console.WriteLine(Encoding.UTF8.GetString(stream.ToArray()));
        return 0;
    }

    // ---- process-check (tests) ----

    private static int ProcessCheckCommand(int pid, string? startedAt)
    {
        if (startedAt == null)
        {
            string? text = ProcessCheck.StartTimeText(pid);
            Console.WriteLine(text ?? "none");
            return text != null ? 0 : 1;
        }
        DateTimeOffset started = DateTimeOffset.Parse(startedAt, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        bool running = ProcessCheck.IsRunning(pid, started);
        Console.WriteLine(running ? "running" : "not running");
        return running ? 0 : 1;
    }

    private static int ProcessCheckTicksCommand(int pid, string? startTicks, string? bootId)
    {
        if (startTicks == null || bootId == null)
        {
            long? ticks = ProcessCheck.StartTicks(pid);
            Console.WriteLine(ticks is long t ? $"{t} {ProcessCheck.BootId()}" : "none");
            return ticks != null ? 0 : 1;
        }
        bool running = ProcessCheck.IsRunning(pid, long.Parse(startTicks, CultureInfo.InvariantCulture), bootId);
        Console.WriteLine(running ? "running" : "not running");
        return running ? 0 : 1;
    }
}
