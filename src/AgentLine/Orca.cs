using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentLine;

/// <summary>
/// Click-to-focus for sessions in Orca's terminals: switches Orca to the session's terminal tab
/// after TerminalWindow has brought up Orca's window. Orca's command line (orca.exe, in the app's
/// resources\bin folder) lists its terminals and can show one, but tells neither the process
/// nor the folder each runs (only Orca's own project folder), so the session's terminal is found
/// by its title: the agent sets its console title and Orca names the terminal after it, as Windows
/// Terminal names tabs. Nothing happens unless exactly one terminal has that title.
/// Asks Orca only for its terminals' handles and titles; reads nothing they show.
/// </summary>
public static class Orca
{
    // Orca's CLI normally answers in ~300 ms. A busy Orca must not keep a background thread
    // waiting long, nor leave the process behind.
    private const int CommandTimeoutMs = 3000;

    // Only handles of the shape Orca uses are passed on: term_ and a GUID.
    private static readonly Regex Handle = new(@"^term_[0-9a-f-]+$");

    /// <summary>
    /// The path of Orca's command line tool for the Orca app at appExe (Orca.exe), or null if
    /// it isn't there.
    /// </summary>
    public static string? CliOf(string appExe)
    {
        string? folder = Path.GetDirectoryName(appExe);
        if (folder == null)
            return null;
        string cli = Path.Combine(folder, "resources", "bin", "orca.exe");
        return File.Exists(cli) ? cli : null;
    }

    /// <summary>
    /// Switches Orca to the one terminal titled consoleTitle, through Orca's CLI at cli.
    /// Does nothing if no terminal or several have that title. Runs on a background thread.
    /// </summary>
    public static void ShowTerminal(string cli, string consoleTitle)
    {
        // A pairing code or environment inherited from an Orca terminal (AgentLine started from
        // one) could point the CLI at another Orca server: ORCA_* values are left out.
        using JsonDocument? doc = ExternalTool.RunJson(cli, ["terminal", "list", "--json"], "ORCA_", CommandTimeoutMs);
        if (doc == null ||
            !doc.RootElement.TryGetProperty("result", out JsonElement result) ||
            !result.TryGetProperty("terminals", out JsonElement terminals) ||
            terminals.ValueKind != JsonValueKind.Array)
            return;

        var list = new List<(string Handle, string Title)>();
        foreach (JsonElement t in terminals.EnumerateArray())
        {
            string? handle = Text(t, "handle");
            string? title = Text(t, "title");
            if (handle != null && title != null && Handle.IsMatch(handle))
                list.Add((handle, title));
        }

        // Exact titles first. Claude Code starts its title with a status sign that changes as it
        // works (a spinner), so either title may have moved on since it was read: then compare
        // without it.
        string? found = OnlyMatch(list, title => title == consoleTitle)
            ?? OnlyMatch(list, title => TerminalWindow.WithoutStatusSign(title) == TerminalWindow.WithoutStatusSign(consoleTitle));
        if (found != null)
            ExternalTool.RunJson(cli, ["terminal", "switch", "--terminal", found, "--json"], "ORCA_", CommandTimeoutMs)?.Dispose();
    }

    // The handle of the one terminal whose title passes the test, or null if none or several do.
    private static string? OnlyMatch(List<(string Handle, string Title)> list, Func<string, bool> test)
    {
        string? found = null;
        foreach (var (handle, title) in list)
        {
            if (!test(title))
                continue;
            if (found != null)
                return null;
            found = handle;
        }
        return found;
    }

    private static string? Text(JsonElement e, string key) =>
        e.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
