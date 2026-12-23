using System.Reflection;
using System.Xml.Linq;

namespace AgentLine;

/// <summary>
/// The colours, by the same keys as the Windows app (Themes/Dark.axaml and Light.axaml, built
/// into the app). Every colour the Linux app uses comes from here; none is written in code.
/// Which palette: Settings.Theme, where "System" follows the desktop's GTK theme (a dark
/// theme gives the dark palette), as the Windows app follows the taskbar's mode.
/// </summary>
public sealed class Palette
{
    private static readonly Dictionary<string, Palette> Loaded = new();
    private readonly Dictionary<string, string> _colours;

    public bool IsDark { get; }

    private Palette(bool dark)
    {
        IsDark = dark;
        _colours = Read(dark ? "Dark" : "Light");
    }

    /// <summary>The palette the settings ask for now.</summary>
    public static Palette Current => For(Settings.Current.Theme switch
    {
        ThemeChoice.Dark => true,
        ThemeChoice.Light => false,
        _ => SystemPrefersDark(),
    });

    public static Palette For(bool dark)
    {
        string name = dark ? "Dark" : "Light";
        lock (Loaded)
        {
            if (!Loaded.TryGetValue(name, out Palette? p))
                Loaded[name] = p = new Palette(dark);
            return p;
        }
    }

    /// <summary>"#rrggbb" or "#aarrggbb" for a key, as written in the theme file.</summary>
    public string Hex(string key) =>
        _colours.TryGetValue(key, out string? hex) ? hex : throw new KeyNotFoundException($"No colour {key} in the palette.");

    /// <summary>The colour as "#rrggbb" without its alpha, for Pango markup and PNGs.</summary>
    public string Rgb(string key)
    {
        string hex = Hex(key);
        return hex.Length == 9 ? "#" + hex[3..] : hex;
    }

    private static Dictionary<string, string> Read(string name)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"AgentLine.Themes.{name}.axaml")
            ?? throw new InvalidOperationException($"Themes/{name}.axaml is not built into the app.");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var colours = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement brush in XDocument.Load(stream).Root!.Elements())
        {
            if (brush.Name.LocalName == "SolidColorBrush"
                && brush.Attribute(x + "Key")?.Value is string key && brush.Attribute("Color")?.Value is string colour)
                colours[key] = colour.StartsWith('#') ? colour.ToLowerInvariant() : "#00000000";   // "Transparent"
        }
        return colours;
    }

    /// <summary>
    /// Whether the desktop uses a dark theme: GTK_THEME, then XFCE's own setting, then GTK's
    /// settings.ini (its prefer-dark switch or the theme's name). Only files are read, no
    /// programs are run, so the panel widget can ask every second.
    /// </summary>
    public static bool SystemPrefersDark()
    {
        static bool Dark(string? theme) => theme != null && theme.Contains("dark", StringComparison.OrdinalIgnoreCase);
        if (Dark(Environment.GetEnvironmentVariable("GTK_THEME")?.Replace(':', ' ')))
            return true;
        string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } c && c.StartsWith('/')
            ? c : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        try
        {
            string xsettings = Path.Combine(config, "xfce4", "xfconf", "xfce-perchannel-xml", "xsettings.xml");
            if (File.Exists(xsettings))
            {
                XElement? themeName = XDocument.Load(xsettings).Descendants("property")
                    .FirstOrDefault(p => (string?)p.Attribute("name") == "ThemeName");
                if (themeName?.Attribute("value")?.Value is string t)
                    return Dark(t);
            }
            string ini = Path.Combine(config, "gtk-3.0", "settings.ini");
            if (File.Exists(ini))
            {
                foreach (string line in File.ReadLines(ini))
                {
                    string l = line.Replace(" ", "");
                    if (l.StartsWith("gtk-application-prefer-dark-theme=", StringComparison.Ordinal))
                        return l.EndsWith("=1") || l.EndsWith("=true", StringComparison.OrdinalIgnoreCase);
                    if (l.StartsWith("gtk-theme-name=", StringComparison.Ordinal) && Dark(l))
                        return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
        }
        return false;
    }
}
