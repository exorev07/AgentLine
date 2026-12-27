using System.Text;
using System.Xml.Linq;

namespace AgentLine;

/// <summary>
/// The widget in the XFCE panel: `agentline status --genmon` prints what the Generic Monitor
/// plugin (xfce4-genmon-plugin) shows, and the plugin runs it every second. It reads the state
/// folder only. What it prints, in genmon's tags:
///   img       the whole widget drawn as one picture (WidgetImage): the logo in its state
///             colour on its tile, line 1 above line 2, +N, like the Windows widget. One picture,
///             because genmon gives a picture and text a button each, and the widget is one button;
///   click     opens the hover panel of the running app: agentline flyout;
///   tool      the tooltip: the session in full, then the others.
/// Nothing at all while no session is open or the widget is hidden (Show the widget off), as the
/// Windows widget shows only while a session is open. The widget's settings apply: size (logo
/// only), project, model, time and +N. Its colours follow the panel's theme (Palette.Current).
/// </summary>
public static class Genmon
{
    /// <summary>
    /// Where the running app keeps the output ready (in $XDG_RUNTIME_DIR, in memory), rewritten
    /// on every refresh. The ~/.local/bin launcher prints it while it is fresh instead of
    /// starting .NET once a second (~3 ms instead of ~130 ms of CPU each time). Missing or a few
    /// seconds old, it means the app isn't running, and the launcher shows nothing.
    /// </summary>
    public static string CachePath => Path.Combine(Path.GetDirectoryName(Instance.SocketPath)!, "genmon.txt");

    /// <summary>What the plugin shows as nothing at all.</summary>
    public const string Nothing = "<txt></txt>";

    /// <summary>Writes the output for the launcher to print, when it has changed.</summary>
    public static void WriteCache(string output)
    {
        try
        {
            string file = CachePath;
            if (File.Exists(file) && File.ReadAllText(file) == output)
            {
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow);   // still fresh
                return;
            }
            Instance.MakeFolder();
            File.WriteAllText(file + ".tmp", output);
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The launcher then shows nothing until the next one is written.
        }
    }

    /// <param name="tooltip">False while the hover panel is open: the tooltip would cover it
    /// (the pointer is still on the widget after the click). An empty tooltip shows nothing.</param>
    public static string Output(DateTimeOffset now, Palette palette, int panelSize, List<SessionState>? orderedSessions = null,
        bool tooltip = true)
    {
        Settings settings = Settings.Current;
        List<SessionState> ordered = orderedSessions ?? Sessions.Ordered(Sessions.Load(clearDead: false), now);
        if (!settings.ShowWidget || ordered.Count == 0)
            return Nothing;

        SessionState s = ordered[0];
        DisplayState state = s.GetDisplayState(now);
        int others = Sessions.Others(ordered);

        string logoColour = palette.Hex(Display.StateBrushKey(state, s.Agent));
        if (state == DisplayState.NeedsYou && now.ToUnixTimeSeconds() % 2 == 1)
            logoColour = "#59" + palette.Rgb(Display.StateBrushKey(state, s.Agent))[1..];   // the Windows pulse fades to 0.35
        var content = new WidgetImage.Content(
            Agent: s.Agent,
            LogoColour: logoColour,
            LogoOnly: settings.WidgetSize == WidgetSize.LogoOnly,
            Action: s.ActionWithSummary(),
            ActionColour: palette.Hex(state == DisplayState.NeedsYou ? "NeedsYouBrush" : "PrimaryTextBrush"),
            Project: settings.ShowProject ? s.Project : "",
            Model: settings.ShowModel ? ModelName.Shorten(s.Model) : "",
            Time: settings.ShowTime ? Display.TimeFor(s, state, now, brief: true) : "",
            Others: settings.ShowOtherCount && others > 0 ? $"+{others}" : "");

        // One picture, so the panel shows one button; its click opens the hover panel.
        var output = new StringBuilder();
        output.Append("<img>").Append(WidgetImage.Png(content, palette, panelSize)).Append("</img>");
        // The click command as it is: genmon cuts it out with strstr and runs it without decoding
        // entities, so an escaped quote (&#39;) would reach the command line as written. Only a
        // "</click>" inside it could cut it short, which no real path holds: then no click.
        string click = SelfLaunch.Command("flyout");
        output.Append("<click>").Append(click.Contains("</click>") ? "" : click).Append("</click>");
        output.Append("<tool>").Append(tooltip ? Escape(Tooltip(ordered, now)) : "").Append("</tool>");
        return output.ToString();
    }

    /// <summary>The first session in full, then one line for each of the others.</summary>
    public static string Tooltip(List<SessionState> ordered, DateTimeOffset now)
    {
        if (ordered.Count == 0)
            return "No Claude Code, Codex or Antigravity session is open.";
        var lines = new List<string> { ordered[0].AgentName };
        lines.AddRange(Display.DetailLines(ordered[0], now));
        if (ordered.Count > 1)
        {
            lines.Add("");
            lines.AddRange(ordered.Skip(1).Select(s => s.AgentName + ": " + Display.Line(s, now)));
        }
        return string.Join("\n", lines);
    }

    // genmon finds its tags by their text, so these are escaped (as in Pango markup).
    private static string Escape(string text) => text
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&#39;").Replace("\"", "&quot;");

    /// <summary>
    /// The panel's height in pixels, from XFCE's saved panel settings (the first panel with a
    /// Generic Monitor in it, else the first panel); 32 when they can't be read.
    /// </summary>
    public static int PanelSize()
    {
        try
        {
            string file = Path.Combine(SelfLaunch.ConfigHome(), "xfce4", "xfconf", "xfce-perchannel-xml", "xfce4-panel.xml");
            XElement root = XDocument.Load(file).Root!;
            XElement? panels = root.Elements("property").FirstOrDefault(p => (string?)p.Attribute("name") == "panels");
            var genmonIds = root.Elements("property").Where(p => (string?)p.Attribute("name") == "plugins")
                .SelectMany(p => p.Elements("property"))
                .Where(p => (string?)p.Attribute("value") == "genmon")
                .Select(p => ((string?)p.Attribute("name") ?? "").Replace("plugin-", ""))
                .ToHashSet();
            int? first = null;
            foreach (XElement panel in panels?.Elements("property") ?? Enumerable.Empty<XElement>())
            {
                int size = int.TryParse((string?)panel.Elements("property")
                    .FirstOrDefault(p => (string?)p.Attribute("name") == "size")?.Attribute("value"), out int v) ? v : 0;
                if (size <= 0) continue;
                first ??= size;
                bool hasGenmon = panel.Elements("property").Where(p => (string?)p.Attribute("name") == "plugin-ids")
                    .SelectMany(p => p.Elements("value")).Any(v2 => genmonIds.Contains((string?)v2.Attribute("value") ?? ""));
                if (hasGenmon) return size;
            }
            return first ?? 32;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or NullReferenceException)
        {
            return 32;
        }
    }
}
