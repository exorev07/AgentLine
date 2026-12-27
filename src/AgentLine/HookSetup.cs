using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentLine;

/// <summary>
/// Adds AgentLine's hook entries to each agent's hook settings, or removes them, leaving every
/// other setting and every other hook as it is:
///   Claude Code: ~/.claude/settings.json, or in CLAUDE_CONFIG_DIR ("hooks" in its settings)
///   Codex:       ~/.codex/hooks.json (or under CODEX_HOME), only when Codex is installed,
///                i.e. that folder exists
///   Antigravity: ~/.gemini/config/hooks.json, only when one of Antigravity's own folders in
///                ~/.gemini exists (see AntigravityInstalled)
/// Claude Code and Codex use the same layout: {"hooks": {"&lt;Event&gt;": [{"matcher": ...,
/// "hooks": [{"type": "command", "command": ..., "timeout": ...}]}]}}. Antigravity's top-level
/// keys are named groups instead, each with its own events; AgentLine's entries are the
/// group "agentline" (see EditGroups).
/// Run by the installer and install.ps1 as `AgentLine.exe --install-hooks` / `--remove-hooks`
/// (see App); that run shows no window and exits with 0 (done, or nothing to change) or 1
/// (failed, and the reason is in error.log).
///
/// A file is only rewritten when the result differs from what is there, and then the
/// original is first copied to &lt;file&gt;.agentline-backup-&lt;time&gt; next to it. A file that
/// isn't valid JSON is never touched.
/// </summary>
public static class HookSetup
{
    /// <summary>One agent's hook settings: which events, and the exact entry for each.</summary>
    private sealed record Target(
        string Name,
        string[] Events,
        string[] ToolEvents,   // events that take a tool-name matcher
        string Matcher,        // the matcher meaning "every tool"
        Func<string, string> Command,   // per event (Antigravity's names the event)
        Func<string, int> Timeout,      // seconds, per event
        bool InOwnGroup = false);       // Antigravity's layout: our entries in a group of their own

    // The events the hook program handles for Claude Code (hooks/README.md). Claude Code may
    // run hook commands through Git Bash on Windows, so forward slashes and a quoted path:
    // that form works in bash and cmd alike. Never change this command: existing installs
    // keep the old one until reinstalled.
    private static Target ClaudeCode => new(
        "Claude Code",
        ["SessionStart", "UserPromptSubmit", "PreToolUse", "PermissionRequest", "Notification",
         "Stop", "StopFailure", "Interrupt", "PostModelSwitch", "SessionEnd"],
        ["PreToolUse", "PermissionRequest"],
        "*",
#if AGENTLINE_LINUX
        // Linux: Claude Code runs it as /bin/sh -c <command>. See LinuxQuoted.
        _ => LinuxQuoted(HookExe),
#else
        _ => "\"" + HookExe.Replace('\\', '/') + "\"",
#endif
        _ => 10);

    // Codex runs hook commands with PowerShell on Windows (its own error text says "command
    // hooks require PowerShell"), where a quoted path alone is just a string: "&" runs it.
    // Single quotes keep PowerShell from reading $ in the path ('' is a quote inside them).
    // Codex's matcher is a regular expression, so ".*" for every tool. It allows at most 3 s
    // for SessionEnd and Interrupt (the hook takes ~0.1 s).
    // Codex asks the user to trust a hook once and again whenever its entry changes, so this
    // command, the matchers and the timeouts must stay exactly the same from version to version.
    private static Target Codex => new(
        "Codex",
        ["SessionStart", "UserPromptSubmit", "PreToolUse", "PermissionRequest", "PostToolUse",
         "PreModelRequest", "PostModelRequest", "Stop", "Interrupt", "SessionEnd"],
        ["PreToolUse", "PermissionRequest", "PostToolUse"],
        ".*",
#if AGENTLINE_LINUX
        // Linux: Codex splits the command into arguments itself and runs it with no shell.
        // See LinuxQuoted.
        _ => LinuxQuoted(HookExe) + " --agent codex",
#else
        _ => "& '" + HookExe.Replace("'", "''") + "' --agent codex",
#endif
        evt => evt is "SessionEnd" or "Interrupt" ? 3 : 10);

    // Antigravity runs hook commands with cmd.exe on Windows (sh on Linux), and loads only six
    // events, of which the hook uses five (hooks/README.md). The event goes on the command line,
    // as some builds left it out of the payload. Its matcher is a regular expression too, but
    // "*" means every tool there (docs, and seen live).
    // "call" first, so the command never starts with a quote: when cmd.exe is given a command
    // that does, it may take off that quote and the last one, depending on how it is started
    // and on whether the path holds ( ) & and the like (tried: a plain quoted path failed under
    // one of the three ways with "odd (x) & y" in it; this form ran under all three). No trust
    // prompt here, unlike Codex, but never change these commands either: existing installs
    // would then hold the old entries until reinstalled.
    private static Target Antigravity => new(
        "Antigravity",
        ["SessionStart", "PreInvocation", "PreToolUse", "PostToolUse", "Stop"],
        ["PreToolUse", "PostToolUse"],
        "*",
#if AGENTLINE_LINUX
        evt => LinuxQuoted(HookExe) + " --agent antigravity --event " + evt,
#else
        evt => "call \"" + HookExe + "\" --agent antigravity --event " + evt,
#endif
        _ => 10,
        InOwnGroup: true);

    // The name of AgentLine's group in Antigravity's hooks.json.
    private const string GroupName = "agentline";

    // How our own entries are recognised: their command names the hook program.
    private const string Marker = "agentline-hook";

#if AGENTLINE_LINUX
    /// <summary>
    /// Where the hook program goes on Linux: ~/.local/share/AgentLine/agentline-hook
    /// ($XDG_DATA_HOME/AgentLine when that is set), next to the state folder.
    /// </summary>
    public static readonly string HookExe = Path.Combine(ErrorLog.Folder, "agentline-hook");

    // The hook's path as one word for both agents' commands on Linux: in single quotes, where
    // nothing is special (spaces, $, *, `, \ stay as they are), with each ' in the path written
    // as '\'' (end the quotes, a quote, quote again). Claude Code runs the command through
    // /bin/sh -c and Codex splits it into arguments itself the way a shell would, without
    // running one; both read this form the same, as one argument holding the exact path.
    // Seen live with a path holding a space, $ and ' (Claude Code 2.1.353, Codex 0.174).
    // Never change this, as with the Windows commands: existing installs would then hold two
    // entries until reinstalled, and Codex would ask to trust its hooks again.
    private static string LinuxQuoted(string path) => "'" + path.Replace("'", "'\\''") + "'";
#else
    /// <summary>Where the installer puts the hook program (the About section checks it too).</summary>
    public static readonly string HookExe = Path.Combine(ErrorLog.Folder, "agentline-hook.exe");
#endif

    /// <summary>
    /// Claude Code's settings file: in CLAUDE_CONFIG_DIR when that is set (Claude Code then
    /// keeps its whole config there), else ~/.claude/settings.json.
    /// </summary>
    public static string DefaultSettingsPath => Path.Combine(
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"),
        "settings.json");

    private static string GeminiHome =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini");

    private static string AntigravityHooksPath => Path.Combine(GeminiHome, "config", "hooks.json");

    /// <summary>
    /// Whether Antigravity is installed: one of the folders its CLI, app or IDE keep in
    /// ~/.gemini. Not ~/.gemini alone, which Gemini CLI uses too. A folder left behind by an
    /// earlier install also counts; that only adds a hooks file nobody reads.
    /// </summary>
    private static bool AntigravityInstalled =>
        new[] { "antigravity", "antigravity-cli", "antigravity-ide" }
            .Any(name => Directory.Exists(Path.Combine(GeminiHome, name)));

    /// <summary>Codex's folder: CODEX_HOME if set, else ~/.codex.</summary>
    private static string CodexHome =>
        Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    /// <summary>
    /// Handles `--install-hooks` / `--remove-hooks`. For tests, `--settings-path &lt;file&gt;`,
    /// `--codex-hooks-path &lt;file&gt;` and `--antigravity-hooks-path &lt;file&gt;` name the files
    /// instead; then only the files named are changed. Returns the exit code, or null when the
    /// arguments ask for neither.
    /// </summary>
    public static int? RunFromCommandLine(string[] args)
    {
        bool install = args.Contains("--install-hooks");
        bool remove = args.Contains("--remove-hooks");
        if (!install && !remove)
            return null;

        string? claudePath = ArgAfter(args, "--settings-path");
        string? codexPath = ArgAfter(args, "--codex-hooks-path");
        string? antigravityPath = ArgAfter(args, "--antigravity-hooks-path");
        bool testing = claudePath != null || codexPath != null || antigravityPath != null;

        int exitCode = 0;
        if (!testing || claudePath != null)
            exitCode |= Run(ClaudeCode, claudePath ?? DefaultSettingsPath, install);

        // Codex: only when it's installed (its folder exists). Removing also cleans up after a
        // Codex that has since been uninstalled, if its file is still there.
        string codexFile = codexPath ?? Path.Combine(CodexHome, "hooks.json");
        bool codexThere = codexPath != null || (install ? Directory.Exists(CodexHome) : File.Exists(codexFile));
        if ((!testing || codexPath != null) && codexThere)
            exitCode |= Run(Codex, codexFile, install);

        // Antigravity the same way.
        string antigravityFile = antigravityPath ?? AntigravityHooksPath;
        bool antigravityThere = antigravityPath != null || (install ? AntigravityInstalled : File.Exists(antigravityFile));
        if ((!testing || antigravityPath != null) && antigravityThere)
            exitCode |= Run(Antigravity, antigravityFile, install);

        return exitCode;
    }

    private static string? ArgAfter(string[] args, string name)
    {
        int at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    // One agent's file. A failure is logged and gives exit code 1, but the other agent's file
    // is still done.
    private static int Run(Target target, string path, bool install)
    {
        try
        {
            Change(target, path, install);
            return 0;
        }
        catch (Exception ex)
        {
            ErrorLog.Write($"{(install ? "Adding" : "Removing")} the {target.Name} hooks", ex);
            return 1;
        }
    }

    /// <summary>
    /// What <see cref="AddForInstalledAgents"/> or <see cref="RemoveFromAgents"/> did for one agent.
    /// </summary>
    public enum Outcome { Added, AlreadyThere, Removed, NoneThere, NotInstalled, Failed }

    /// <summary>
    /// The settings window's "Remove hooks" button: takes AgentLine's hooks out of each agent's
    /// file, as the uninstaller does, and leaves the user's own hooks. A missing file is left
    /// missing (NoneThere). Failures are logged to error.log. One result per agent, by name.
    /// </summary>
    public static IReadOnlyList<(string Agent, Outcome Outcome)> RemoveFromAgents()
    {
        return [(ClaudeCode.Name, Remove(ClaudeCode, DefaultSettingsPath)),
                (Codex.Name, Remove(Codex, Path.Combine(CodexHome, "hooks.json"))),
                (Antigravity.Name, Remove(Antigravity, AntigravityHooksPath))];

        static Outcome Remove(Target target, string path)
        {
            if (!File.Exists(path))
                return Outcome.NoneThere;
            try
            {
                return Change(target, path, install: false) ? Outcome.Removed : Outcome.NoneThere;
            }
            catch (Exception ex)
            {
                ErrorLog.Write($"Removing the {target.Name} hooks (settings window)", ex);
                return Outcome.Failed;
            }
        }
    }

    /// <summary>
    /// The settings window's "Add hooks" button: adds AgentLine's hooks for each agent that is
    /// installed (its folder exists: CLAUDE_CONFIG_DIR or ~/.claude, CODEX_HOME or ~/.codex, Antigravity's folders
    /// in ~/.gemini), e.g. one installed after AgentLine. The same edit the installer makes; a
    /// file already set up isn't touched. Failures are logged to error.log. One result per
    /// agent, by name.
    /// </summary>
    public static IReadOnlyList<(string Agent, Outcome Outcome)> AddForInstalledAgents()
    {
        string claudeHome = Path.GetDirectoryName(DefaultSettingsPath)!;
        return [(ClaudeCode.Name, Add(ClaudeCode, Directory.Exists(claudeHome), DefaultSettingsPath)),
                (Codex.Name, Add(Codex, Directory.Exists(CodexHome), Path.Combine(CodexHome, "hooks.json"))),
                (Antigravity.Name, Add(Antigravity, AntigravityInstalled, AntigravityHooksPath))];

        static Outcome Add(Target target, bool installed, string path)
        {
            if (!installed)
                return Outcome.NotInstalled;
            try
            {
                return Change(target, path, install: true) ? Outcome.Added : Outcome.AlreadyThere;
            }
            catch (Exception ex)
            {
                ErrorLog.Write($"Adding the {target.Name} hooks (settings window)", ex);
                return Outcome.Failed;
            }
        }
    }

    /// <summary>
    /// Adds (install true) or removes AgentLine's hooks in the given hook settings file.
    /// Returns true when the file was rewritten, false when it already was as wanted.
    /// </summary>
    private static bool Change(Target target, string path, bool install)
    {
        // A settings file is often a symlink into a dotfiles folder (on Windows too, with
        // mklink). Renaming the new file over the link would replace the link with a plain file,
        // so work on the file it finally points to: read it, back it up next to it and swap the
        // new one in next to it. The link itself is left as it is.
        path = FinalTarget(path);
        string text = File.Exists(path) ? File.ReadAllText(path) : "";
        JsonObject settings;
        if (string.IsNullOrWhiteSpace(text))
        {
            settings = new JsonObject();
        }
        else
        {
            // Throws on anything that isn't a plain JSON object, so such a file is left alone.
            settings = JsonNode.Parse(text) as JsonObject
                ?? throw new InvalidDataException($"{path} does not hold a JSON object; left untouched.");
        }
        JsonNode? before = settings.DeepClone();

        // Already as wanted: false, and the file is left as it is.
        if (!(target.InOwnGroup ? EditGroups(settings, target, install, path) : EditHooks(settings, target, install, path)))
            return false;

        // Nothing to change (already installed, or nothing to remove): don't rewrite the file,
        // or every reinstall would leave another identical backup behind.
        bool unchanged = text.Trim().Length == 0
            ? settings.Count == 0
            : JsonNode.DeepEquals(before, settings);
        if (unchanged)
            return false;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (File.Exists(path))
        {
            // Named to the second: two changes in one second (Remove hooks, then Add hooks)
            // keep the first backup, the file as it was before AgentLine touched it.
            string backup = $"{path}.agentline-backup-{DateTime.Now:yyyyMMdd-HHmmss}";
            if (!File.Exists(backup))
                File.Copy(path, backup);
        }

        // Keep the file's own line endings: the agents write theirs with \n even on Windows, and
        // a file whose every line changed would look rewritten in a diff or a dotfiles repo. A
        // new file gets the system's.
        string newLine = text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : Environment.NewLine;
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            NewLine = newLine,
            // Keep characters such as < > & ' and non-English text readable rather than \u-escaped.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        // Written to a temporary file first, then swapped in, so the settings file is never
        // left half-written.
        string temp = path + ".agentline-tmp";
#if AGENTLINE_LINUX
        WriteWithModeOf(path, temp, settings.ToJsonString(options) + newLine);
#else
        File.WriteAllText(temp, settings.ToJsonString(options) + newLine, new UTF8Encoding(false));
#endif
        File.Move(temp, path, overwrite: true);
        return true;
    }

    // Claude Code's and Codex's layout: our entries among the user's own in "hooks".
    // False when they are already as wanted.
    private static bool EditHooks(JsonObject settings, Target target, bool install, string path)
    {
        JsonObject hooks;
        bool wasNull = settings.ContainsKey("hooks") && settings["hooks"] is null;
        bool made = false;
        if (settings["hooks"] is JsonObject existing)
            hooks = existing;
        else if (settings["hooks"] is null)
        {
            settings["hooks"] = hooks = new JsonObject();
            made = true;
        }
        else
            throw new InvalidDataException($"\"hooks\" in {path} is not an object; left untouched.");
        bool wasEmpty = hooks.Count == 0;

        // Each entry is put right where it stands rather than all of ours taken out and added
        // again at the end: Codex knows a trusted hook by its event and its place in that
        // event's list ("session_start:0:0" in its config.toml), so moving ours, or moving
        // another tool's entry by taking ours out from in front of it, would make Codex ask
        // the user to trust both again. Only a new entry (e.g. an event a newer AgentLine
        // handles) goes at the end of its event's list.
        foreach (string evt in hooks.Select(p => p.Key).ToList())
        {
            if (!install || !target.Events.Contains(evt))
                SetOurs(hooks, evt, null);
        }
        if (install)
        {
            foreach (string evt in target.Events)
                SetOurs(hooks, evt, OurEntry(evt, target));
        }
        // Left empty: put "hooks" back as it was. Only one this call emptied, or made, goes, so
        // a user's own "hooks": {} or null isn't edited away when there was nothing to remove.
        if (hooks.Count == 0)
        {
            if (wasNull)
                settings["hooks"] = null;
            else if (made || !wasEmpty)
                settings.Remove("hooks");
        }
        return true;
    }

    // Antigravity's layout: {"<group>": {"enabled": ..., "<Event>": [handler, or for a tool event
    // {"matcher": ..., "hooks": [handler, ...]}, ...]}, ...}. Ours is the group "agentline",
    // written whole. Our entries anywhere else (e.g. copied into another group by hand) are taken
    // out, as for the other agents, and a group left with nothing but "enabled" goes too.
    // False when ours are already as wanted.
    private static bool EditGroups(JsonObject root, Target target, bool install, string path)
    {
        JsonObject wanted = OurGroup(target);
        if (install && root[GroupName] is JsonObject current && JsonNode.DeepEquals(current, wanted)
            && !root.Any(p => p.Key != GroupName && HasOurs(p.Value)))
            return false;

        // Where our group stands, so a changed one goes back in the same place (the number of
        // groups before it that stay).
        int place = -1;
        foreach (string name in root.Select(p => p.Key).ToList())
        {
            if (name == GroupName)
                place = root.IndexOf(name);
            if (root[name] is not JsonObject group || !RemoveOursFromGroup(group))
                continue;
            if (group.All(p => p.Key == "enabled"))
                root.Remove(name);
        }
        if (install)
        {
            // Something of the user's own under our name, with ours taken out: not ours to replace.
            if (root.ContainsKey(GroupName))
                throw new InvalidDataException($"{path} has a hook group \"{GroupName}\" that isn't AgentLine's; left untouched.");
            if (place >= 0)
                root.Insert(place, GroupName, wanted);
            else
                root[GroupName] = wanted;
        }
        return true;
    }

    private static JsonObject OurGroup(Target target)
    {
        var group = new JsonObject();
        foreach (string evt in target.Events)
        {
            var handler = new JsonObject
            {
                ["type"] = "command",
                ["command"] = target.Command(evt),
                ["timeout"] = target.Timeout(evt),
            };
            group[evt] = target.ToolEvents.Contains(evt)
                ? new JsonArray(new JsonObject { ["matcher"] = target.Matcher, ["hooks"] = new JsonArray(handler) })
                : new JsonArray(handler);
        }
        return group;
    }

    // Takes our handlers out of one Antigravity group; a matcher entry or event left empty by
    // that goes too. True when anything was taken out. Anything not shaped like a hook list
    // is left as it is.
    private static bool RemoveOursFromGroup(JsonObject group)
    {
        bool removed = false;
        foreach (string evt in group.Select(p => p.Key).ToList())
        {
            if (group[evt] is not JsonArray entries)
                continue;
            bool removedHere = false;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (IsOurs(entries[i]))
                {
                    entries.RemoveAt(i);
                    removedHere = true;
                }
                else if (entries[i] is JsonObject wrapper && wrapper["hooks"] is JsonArray inner && inner.Any(IsOurs))
                {
                    for (int j = inner.Count - 1; j >= 0; j--)
                    {
                        if (IsOurs(inner[j]))
                            inner.RemoveAt(j);
                    }
                    if (inner.Count == 0)
                        entries.RemoveAt(i);
                    removedHere = true;
                }
            }
            if (removedHere && entries.Count == 0)
                group.Remove(evt);
            removed |= removedHere;
        }
        return removed;
    }

    // Whether any handler in this part of the file is ours.
    private static bool HasOurs(JsonNode? node) => node switch
    {
        JsonObject o => IsOurs(o) || o.Any(p => HasOurs(p.Value)),
        JsonArray a => a.Any(HasOurs),
        _ => false,
    };

    // The file a symlink finally points to (through any chain of links, relative ones from the
    // link's own folder), or the path as it is when it isn't a link. A link whose target is
    // missing gives that target, which is then created. A loop throws, so the file is left
    // alone and the reason logged.
    private static string FinalTarget(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget == null)
            return path;
        return info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
    }

#if AGENTLINE_LINUX
    // Writes the new settings to the temporary file with the settings file's own permissions.
    // A settings file can hold API keys, so it's often its owner's alone (600); renaming a file
    // made with the default mode (usually 644) over it would open it up. So the temporary file
    // is created with that mode from the start (open(2) only ever narrows it by the umask) and
    // then set to it exactly. A leftover one from an earlier run is deleted first, since an
    // existing file keeps the mode it has. A settings file that doesn't exist yet gets the
    // default mode, as any new file does.
    private static void WriteWithModeOf(string path, string temp, string text)
    {
        // Only the Linux build compiles this; the check tells the platform analyzer (CA1416) so.
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        UnixFileMode? mode = File.Exists(path) ? File.GetUnixFileMode(path) : null;
        File.Delete(temp);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (mode is UnixFileMode createMode)
            options.UnixCreateMode = createMode;
        using (var writer = new StreamWriter(temp, new UTF8Encoding(false), options))
            writer.Write(text);
        if (mode is UnixFileMode exactMode)
            File.SetUnixFileMode(temp, exactMode);
    }

#endif
    // Leaves one event's list with exactly one entry of ours, `wanted`, or with none when it is
    // null, keeping every entry's place. The first entry that holds only our hooks becomes
    // `wanted` where it stands (untouched when it already is); our hooks anywhere else in the
    // list are taken out, and an entry left empty by that goes. With no such entry, `wanted`
    // goes at the end. An event left with no entries goes too. Something not shaped like a hook
    // list is left as it is, unless we need to add to it.
    private static void SetOurs(JsonObject hooks, string evt, JsonObject? wanted)
    {
        if (hooks[evt] is not JsonArray groups)
        {
            if (wanted == null)
                return;
            if (hooks[evt] is not null)
                throw new InvalidDataException($"\"hooks.{evt}\" is not a list; left untouched.");
            hooks[evt] = new JsonArray(wanted);
            return;
        }

        bool placed = false;
        bool removed = false;
        for (int i = 0; i < groups.Count; i++)
        {
            if (groups[i] is not JsonObject group || group["hooks"] is not JsonArray inner || !inner.Any(IsOurs))
                continue;
            if (wanted != null && !placed && inner.All(IsOurs))
            {
                if (!JsonNode.DeepEquals(group, wanted))
                    groups[i] = wanted;
                placed = true;
                continue;
            }
            for (int j = inner.Count - 1; j >= 0; j--)
            {
                if (IsOurs(inner[j]))
                {
                    inner.RemoveAt(j);
                    removed = true;
                }
            }
            if (inner.Count == 0)
                groups.RemoveAt(i--);
        }
        if (wanted != null && !placed)
            groups.Add(wanted);
        // An event list left empty goes, but only one emptied here: a user's own empty list stays.
        if (groups.Count == 0 && removed)
            hooks.Remove(evt);
    }

    private static bool IsOurs(JsonNode? hook) =>
        hook is JsonObject o
        && o["command"] is JsonValue v
        && v.TryGetValue(out string? command)
        && command.Contains(Marker, StringComparison.OrdinalIgnoreCase);

    private static JsonObject OurEntry(string evt, Target target)
    {
        var entry = new JsonObject();
        if (target.ToolEvents.Contains(evt))
            entry["matcher"] = target.Matcher;
        entry["hooks"] = new JsonArray(new JsonObject
        {
            ["type"] = "command",
            ["command"] = target.Command(evt),
            ["timeout"] = target.Timeout(evt),
        });
        return entry;
    }
}
