using System.Text;

namespace AgentLine;

/// <summary>
/// How to run this same agentline again (from the panel widget's click, the autostart entry):
/// the ~/.local/bin launcher install.sh made, when it's there, else this program itself with
/// the runtime it is running on (DOTNET_ROOT).
/// </summary>
public static class SelfLaunch
{
    // The launcher's second line (install.sh writes it; the same text).
    private const string LauncherMark = "# AgentLine launcher, made by install.sh (./install.sh --uninstall removes it).";

    public static string ConfigHome() =>
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c && c.StartsWith('/')
            ? c : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

    /// <summary>The program and the arguments to put before ours, as separate words.</summary>
    public static List<string> Words()
    {
        string launcher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "agentline");
        try
        {
            if (File.Exists(launcher) && File.ReadLines(launcher).Take(3).Contains(LauncherMark))
                return new List<string> { launcher };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        string self = Environment.ProcessPath ?? "agentline";
        string? root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        return root is { Length: > 0 }
            ? new List<string> { "env", "DOTNET_ROOT=" + root, self }
            : new List<string> { self };
    }

    /// <summary>A command line as a shell would split it (single quotes, as for the hooks).</summary>
    public static string Command(params string[] args) =>
        string.Join(" ", Words().Concat(args).Select(Quote));

    private static string Quote(string word) =>
        word.Length > 0 && word.All(c => char.IsAsciiLetterOrDigit(c) || "/._-=+:,@".Contains(c))
            ? word : "'" + word.Replace("'", "'\\''") + "'";
}

/// <summary>
/// Start at login on Linux: an XDG autostart entry, ~/.config/autostart/agentline.desktop.
/// install.sh creates it (on), and keeps an existing one's choice on a reinstall; turning it off
/// here marks it Hidden=true rather than deleting it (the XDG way of saying "don't start"), as
/// the Windows app marks its Run entry disabled. --uninstall deletes it.
/// </summary>
public static class Autostart
{
    public static string FilePath => Path.Combine(SelfLaunch.ConfigHome(), "autostart", "agentline.desktop");

    /// <summary>True if the entry exists and isn't switched off.</summary>
    public static bool IsOn
    {
        get
        {
            try
            {
                if (!File.Exists(FilePath)) return false;
                foreach (string line in File.ReadLines(FilePath))
                {
                    string l = line.Trim();
                    if (l.Equals("Hidden=true", StringComparison.OrdinalIgnoreCase)
                        || l.Equals("X-GNOME-Autostart-enabled=false", StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Writes the entry, on or off, with the current way to start AgentLine.</summary>
    public static void Set(bool on)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var text = new StringBuilder();
        text.Append("[Desktop Entry]\n");
        text.Append("Type=Application\n");
        text.Append("Name=AgentLine\n");
        text.Append("Comment=Shows what Claude Code, Codex and Antigravity are doing, in the panel\n");
        text.Append("Exec=").Append(string.Join(" ", SelfLaunch.Words().Select(DesktopQuote))).Append('\n');
        text.Append("Terminal=false\n");
        text.Append("X-GNOME-Autostart-enabled=").Append(on ? "true" : "false").Append('\n');
        text.Append("Hidden=").Append(on ? "false" : "true").Append('\n');
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, text.ToString());
        File.Move(temp, FilePath, overwrite: true);
    }

    /// <summary>Handles `--start-at-login on|off`. Returns the exit code, or null when not asked.</summary>
    public static int? RunFromCommandLine(string[] args)
    {
        int at = Array.IndexOf(args, "--start-at-login");
        if (at < 0)
            return null;
        string value = at + 1 < args.Length ? args[at + 1] : "";
        if (value is not ("on" or "off"))
        {
            Console.Error.WriteLine("Usage: agentline --start-at-login on|off");
            return 2;
        }
        Set(value == "on");
        return 0;
    }

    // The desktop entry spec's quoting for Exec: in double quotes, with " ` $ \ escaped, and
    // % doubled (a field code otherwise). The whole value is then read as a string, whose own
    // escapes come first, so each of those backslashes is written doubled: \\$ in the file is \$
    // to the Exec rules. (A single \$ is an escape GLib refuses, and the entry wouldn't run.)
    internal static string DesktopQuote(string word)
    {
        word = word.Replace("%", "%%");
        if (word.Length > 0 && word.All(c => char.IsAsciiLetterOrDigit(c) || "/._-=+:,@%".Contains(c)))
            return word;
        var sb = new StringBuilder("\"");
        foreach (char c in word)
        {
            if (c is '"' or '`' or '$') sb.Append("\\\\");   // two backslashes, then the character
            else if (c == '\\') sb.Append("\\\\\\");     // three, then this one: four in all
            sb.Append(c);
        }
        return sb.Append('"').ToString();
    }
}

/// <summary>
/// The applications menu's AgentLine entry, ~/.local/share/applications/agentline.desktop: it
/// opens the settings (`agentline settings`, which starts AgentLine first when it isn't running),
/// so the settings and the menu are reachable with no tray icon. install.sh adds it
/// (`--app-menu-entry on`); --uninstall removes it. Its icon is AgentLine's logo, which
/// install.sh puts next to the app (agentline.svg).
/// </summary>
public static class AppMenuEntry
{
    public static string FilePath => Path.Combine(Path.GetDirectoryName(ErrorLog.Folder)!, "applications", "agentline.desktop");

    public static int? RunFromCommandLine(string[] args)
    {
        int at = Array.IndexOf(args, "--app-menu-entry");
        if (at < 0)
            return null;
        string value = at + 1 < args.Length ? args[at + 1] : "";
        if (value == "off")
        {
            File.Delete(FilePath);
            return 0;
        }
        if (value != "on")
        {
            Console.Error.WriteLine("Usage: agentline --app-menu-entry on|off");
            return 2;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string icon = Path.Combine(ErrorLog.Folder, "agentline.svg");
        var text = new StringBuilder();
        text.Append("[Desktop Entry]\n");
        text.Append("Type=Application\n");
        text.Append("Name=AgentLine\n");
        text.Append("Comment=Shows what Claude Code, Codex and Antigravity are doing, in the panel: settings\n");
        text.Append("Exec=").Append(string.Join(" ", SelfLaunch.Words().Append("settings").Select(Autostart.DesktopQuote))).Append('\n');
        text.Append("Icon=").Append(File.Exists(icon) ? icon : "preferences-system").Append('\n');
        text.Append("Terminal=false\n");
        text.Append("Categories=Utility;Development;\n");
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, text.ToString());
        File.Move(temp, FilePath, overwrite: true);
        return 0;
    }
}
