using System.Diagnostics;

namespace AgentLine;

/// <summary>
/// Puts the widget into the XFCE panel, or takes it out: a Generic Monitor plugin
/// (xfce4-genmon-plugin) that runs `agentline status --genmon` every second, just left of the
/// tray, as the Windows widget sits just left of the tray. Done through xfconf, the way XFCE's
/// own tools change the panel: the new plugin's id and type under /plugins, its place in the
/// panel's plugin-ids, its settings, then the panel restarts to load it. The settings go to both
/// places genmon has kept them: ~/.config/xfce4/panel/genmon-N.rc (up to 4.1) and xfconf, under
/// /plugins/plugin-N (from 4.2, which doesn't read the file), so an update of genmon keeps the
/// widget. Before the first change the panel's settings file is copied, to
/// xfce4-panel.xml.agentline-backup-time next to it; later changes keep that one copy, the panel
/// as it was before AgentLine. Ours is recognised by its command, in either place.
///   agentline panel-widget add | remove
/// </summary>
public static class PanelWidget
{
    private const string Channel = "xfce4-panel";
    private const int UpdatePeriodMs = 1000;
    private const string Font = "Sans 10";

    public static int? RunFromCommandLine(string[] args)
    {
        if (args.Length < 2 || args[0] != "panel-widget" || args[1] is not ("add" or "remove"))
            return null;
        try
        {
            if (!Has("xfconf-query"))
            {
                Console.Error.WriteLine("This isn't an XFCE desktop (no xfconf-query): add the widget to your panel by hand, see docs/linux.md.");
                return 1;
            }
            return args[1] == "add" ? Add() : Remove();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ErrorLog.Write("agentline panel-widget " + args[1], ex);
            Console.Error.WriteLine($"Failed: {ex.Message}");
            return 1;
        }
    }

    private static string PanelFolder => Path.Combine(SelfLaunch.ConfigHome(), "xfce4", "panel");

    private static int Add()
    {
        string[] pluginFolders =
        {
            "/usr/lib/x86_64-linux-gnu/xfce4/panel/plugins", "/usr/lib/aarch64-linux-gnu/xfce4/panel/plugins",
            "/usr/lib/xfce4/panel/plugins", "/usr/lib64/xfce4/panel/plugins", "/usr/local/lib/xfce4/panel/plugins",
        };
        // Tests only: a folder with a made-up plugin file, for machines without XFCE.
        if (Environment.GetEnvironmentVariable("AGENTLINE_PANEL_PLUGINS") is { Length: > 0 } testFolder)
            pluginFolders = new[] { testFolder };
        if (!pluginFolders.Any(f => File.Exists(Path.Combine(f, "libgenmon.so"))))
        {
            Console.Error.WriteLine("The Generic Monitor plugin (xfce4-genmon-plugin) isn't installed. Install it, then run this again. Without it, 'agentline flyout' opens the session list.");
            return 1;
        }
        if (Ours().Count > 0)
        {
            Console.WriteLine("The widget is already in the panel.");
            return 0;
        }
        Backup();
        string panel = PanelWithTray();
        List<int> ids = PluginIds(panel);
        int id = Math.Max(ids.DefaultIfEmpty(0).Max(), AllPluginNumbers().DefaultIfEmpty(0).Max()) + 1;
        Directory.CreateDirectory(PanelFolder);
        string command = SelfLaunch.Command("status", "--genmon");
        File.WriteAllText(Path.Combine(PanelFolder, $"genmon-{id}.rc"),
            $"Command={command}\nUseLabel=0\nText=\nUpdatePeriod={UpdatePeriodMs}\nFont={Font}\n");
        string plugin = $"/plugins/plugin-{id}";
        Xfconf("-p", plugin, "-n", "-t", "string", "-s", "genmon");
        // The names and types genmon 4.2 and later use (its scripts/migrate_to_xfconf.sh).
        Xfconf("-p", plugin + "/command", "-n", "-t", "string", "-s", command);
        Xfconf("-p", plugin + "/use-label", "-n", "-t", "bool", "-s", "false");
        Xfconf("-p", plugin + "/text", "-n", "-t", "string", "-s", "");
        Xfconf("-p", plugin + "/update-period", "-n", "-t", "int", "-s", UpdatePeriodMs.ToString());
        Xfconf("-p", plugin + "/enable-single-row", "-n", "-t", "bool", "-s", "true");
        Xfconf("-p", plugin + "/font", "-n", "-t", "string", "-s", Font);

        // Just left of the tray (systray or the status-notifier plugins), else at the end.
        var trays = new HashSet<string> { "systray", "statusnotifier", "xapp-status-plugin" };
        int at = ids.FindIndex(i => trays.Contains(PluginType(i)));
        ids.Insert(at < 0 ? ids.Count : at, id);
        SetPluginIds(panel, ids);
        RestartPanel();
        Console.WriteLine($"Added the widget to the panel (plugin {id}).");
        return 0;
    }

    private static int Remove()
    {
        List<int> ours = Ours();
        if (ours.Count == 0)
        {
            Console.WriteLine("The widget isn't in the panel.");
            return 0;
        }
        Backup();
        // From every panel: it may have been moved to another one since.
        foreach (string property in PanelProperties())
        {
            List<int> ids = PluginIds(property);
            if (ids.Any(ours.Contains))
                SetPluginIds(property, ids.Where(i => !ours.Contains(i)).ToList());
        }
        // A Generic Monitor saves its settings once more as it quits, so they are deleted only
        // after the restart has ended it.
        List<int> running = PluginProcesses(ours);
        RestartPanel();
        for (int i = 0; i < 50 && running.Any(p => Directory.Exists($"/proc/{p}")); i++)
            Thread.Sleep(100);
        foreach (int id in ours)
        {
            Xfconf("-p", $"/plugins/plugin-{id}", "-r", "-R");
            string rc = Path.Combine(PanelFolder, $"genmon-{id}.rc");
            if (File.Exists(rc))   // File.Delete throws when the folder isn't there either
                File.Delete(rc);
        }
        Console.WriteLine("Removed the widget from the panel.");
        return 0;
    }

    // Our Generic Monitors: genmon plugins whose command, in the rc file or in xfconf, runs
    // agentline status --genmon.
    private static List<int> Ours() =>
        AllPluginNumbers().Where(id => PluginType(id) == "genmon"
            && (IsOurRc(Path.Combine(PanelFolder, $"genmon-{id}.rc"))
                || IsOurCommand(Xfconf(new[] { "-p", $"/plugins/plugin-{id}/command" }, allowFailure: true)))).ToList();

    private static bool IsOurCommand(string command) =>
        command.Contains("agentline", StringComparison.Ordinal) && command.Contains("status --genmon", StringComparison.Ordinal);

    private static bool IsOurRc(string rc)
    {
        try
        {
            return File.Exists(rc) && File.ReadLines(rc).Any(l => l.StartsWith("Command=", StringComparison.Ordinal) && IsOurCommand(l));
        }
        catch (IOException)
        {
            return false;
        }
    }

    // Each panel's list of plugins, /panels/panel-N/plugin-ids.
    private static List<string> PanelProperties() =>
        Xfconf("-l").Split('\n').Select(l => l.Trim())
            .Where(l => l.StartsWith("/panels/panel-", StringComparison.Ordinal) && l.EndsWith("/plugin-ids", StringComparison.Ordinal))
            .ToList();

    // Where a new widget goes: the panel with the tray, or the first.
    private static string PanelWithTray() =>
        PanelProperties().FirstOrDefault(p => PluginIds(p).Any(i => PluginType(i) is "systray" or "statusnotifier" or "xapp-status-plugin"))
            ?? "/panels/panel-1/plugin-ids";

    private static List<int> PluginIds(string property) =>
        Xfconf("-p", property).Split('\n').Skip(2).Select(l => int.TryParse(l.Trim(), out int v) ? v : -1).Where(v => v >= 0).ToList();

    private static void SetPluginIds(string property, List<int> ids)
    {
        if (ids.Count == 0)
        {
            Xfconf("-p", property, "-r");   // xfconf-query can't write an empty list
            return;
        }
        var args = new List<string> { "-p", property, "-n", "-a" };
        foreach (int id in ids)
            args.AddRange(new[] { "-t", "int", "-s", id.ToString() });
        Xfconf(args.ToArray());
    }

    private static IEnumerable<int> AllPluginNumbers() =>
        Xfconf("-l").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("/plugins/plugin-", StringComparison.Ordinal) && l.Count(c => c == '/') == 2)
            .Select(l => int.TryParse(l["/plugins/plugin-".Length..], out int v) ? v : -1)
            .Where(v => v >= 0)
            .Distinct();

    private static string PluginType(int id) => Xfconf(new[] { "-p", $"/plugins/plugin-{id}" }, allowFailure: true).Trim();

    // Only when there is no backup yet: the one kept is the panel as it was before AgentLine first
    // changed it, and adding or removing the widget again doesn't pile up more.
    private static void Backup()
    {
        string folder = Path.Combine(SelfLaunch.ConfigHome(), "xfce4", "xfconf", "xfce-perchannel-xml");
        string file = Path.Combine(folder, "xfce4-panel.xml");
        if (File.Exists(file) && !Directory.EnumerateFiles(folder, "xfce4-panel.xml.agentline-backup-*").Any())
            File.Copy(file, $"{file}.agentline-backup-{DateTime.Now:yyyyMMdd-HHmmss}");
    }

    // The processes of these plugins: XFCE runs each as "wrapper-2.0 .../libgenmon.so N ...".
    private static List<int> PluginProcesses(List<int> ids)
    {
        var found = new List<int>();
        foreach (string folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), out int pid))
                continue;
            try
            {
                string[] args = File.ReadAllText(Path.Combine(folder, "cmdline")).Split('\0');
                int at = Array.FindIndex(args, a => a.EndsWith("/libgenmon.so", StringComparison.Ordinal));
                if (at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int id) && ids.Contains(id))
                    found.Add(pid);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ended meanwhile, or not ours to read.
            }
        }
        return found;
    }

    // The panel's program and process name; tests only can give a stand-in's, so a real panel
    // on the test machine is never counted, restarted or started.
    private static string PanelProgram =>
        Environment.GetEnvironmentVariable("AGENTLINE_PANEL_PROGRAM") is { Length: > 0 } name ? name : "xfce4-panel";

    /// <summary>
    /// Restarts the panel so it loads the change, and makes sure one is running afterwards.
    /// Only a running panel is restarted: `xfce4-panel -r` with none waits for one forever (seen),
    /// and a panel that isn't running reads the change when it next starts. The restart sometimes
    /// leaves no panel at all: the new one finds the old one still there and quits ("There is
    /// already a running instance", 3 restarts in 6 on XFCE 4.18 in WSL, the same without
    /// AgentLine). Either way that shows within 0.2 s, so after 3 s without a new panel that
    /// stays, one is started, the way the session starts it.
    /// </summary>
    private static void RestartPanel()
    {
        List<int> before = PanelProcesses();
        if (before.Count == 0 || !Has(PanelProgram))
        {
            Console.WriteLine("The panel isn't running: it shows the change when it next starts.");
            return;
        }
        Run(PanelProgram, new[] { "-r" }, allowFailure: true, timeout: TimeSpan.FromSeconds(10));
        for (int i = 0; i < 30; i++)
        {
            Thread.Sleep(100);
            // The old panel starts the new one just before it ends, and a new one that starts
            // while the old still owns the panel's D-Bus name quits at once ("There is already a
            // running instance"). So the restart worked only once every old panel has ended and
            // a new one is still running a moment later.
            List<int> now = PanelProcesses();
            if (now.Count > 0 && !now.Any(before.Contains))
            {
                Thread.Sleep(500);
                if (PanelProcesses().Count > 0)
                    return;   // restarted
            }
        }
        if (PanelProcesses().Count > 0)
            return;   // the old one still runs: nothing was lost
        // setsid, and no terminal for its input and output: closing the terminal this command
        // ran in mustn't take the panel with it, nor fill a pipe nobody reads.
        Run("sh", new[] { "-c", "setsid \"$0\" < /dev/null > /dev/null 2>&1 &", PanelProgram }, allowFailure: true,
            timeout: TimeSpan.FromSeconds(10));
        Console.WriteLine("The panel didn't come back after its restart, so it was started again.");
    }

    // This user's running panels: processes named like the panel's program (/proc/N/comm), whose
    // real user is ours (/proc/N/status, Uid line), so another user's panel never counts.
    private static List<int> PanelProcesses()
    {
        string? me = UidOf("/proc/self/status");
        string name = PanelProgram.Length > 15 ? PanelProgram[..15] : PanelProgram;   // comm keeps 15 characters
        var found = new List<int>();
        foreach (string folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), out int pid))
                continue;
            try
            {
                if (File.ReadAllText(Path.Combine(folder, "comm")).TrimEnd('\n') == name
                    && UidOf(Path.Combine(folder, "status")) == me)
                    found.Add(pid);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ended meanwhile, or not ours to read.
            }
        }
        return found;
    }

    private static string? UidOf(string statusFile) =>
        File.ReadLines(statusFile).FirstOrDefault(l => l.StartsWith("Uid:", StringComparison.Ordinal))?
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);

    private static string Xfconf(params string[] args) => Xfconf(args, allowFailure: false);

    private static string Xfconf(string[] args, bool allowFailure) =>
        Run("xfconf-query", new[] { "-c", Channel }.Concat(args).ToArray(), allowFailure);

    private static string Run(string program, string[] args, bool allowFailure, TimeSpan? timeout = null)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string a in args)
            info.ArgumentList.Add(a);
        using Process p = Process.Start(info) ?? throw new InvalidOperationException($"Couldn't run {program}.");
        // Read both outputs at once, in the background: reading one to its end first could wait
        // forever on a program that fills the other.
        Task<string> outputTask = p.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeout ?? Timeout.InfiniteTimeSpan))
        {
            p.Kill(entireProcessTree: true);
            p.WaitForExit();
            if (!allowFailure)
                throw new InvalidOperationException($"{program} {string.Join(' ', args)} didn't finish.");
            return "";
        }
        p.WaitForExit();   // with a time limit the call above doesn't wait for the outputs to end
        string output = outputTask.Result;
        string error = errorTask.Result;
        if (p.ExitCode != 0 && !allowFailure)
            throw new InvalidOperationException($"{program} {string.Join(' ', args)} failed: {error.Trim()}");
        return output;
    }

    private static bool Has(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(d => d.Length > 0 && File.Exists(Path.Combine(d, program)));
}
