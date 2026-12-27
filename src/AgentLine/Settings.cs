using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentLine;

/// <summary>Which palette the box, flyout, menu and settings window use.</summary>
public enum ThemeChoice
{
    System,   // follow Windows' mode for the taskbar (light or dark)
    Dark,
    Light,
}

/// <summary>How much of the session the widget shows on the taskbar.</summary>
public enum WidgetSize
{
    Full,       // the logo and two lines of text (narrower, or the logo alone, when the taskbar is crowded)
    LogoOnly,   // always just the logo, on a tile that shows the state, even with room to spare
}

/// <summary>The widget's fill on the taskbar.</summary>
public enum WidgetBackground
{
    System,       // see-through while Windows' Transparency effects are on, else solid
    SeeThrough,   // a faint wash that lets the taskbar's own material show through
    Solid,
}

/// <summary>What a left-click on the tray icon does.</summary>
public enum TrayClickAction
{
    OpenSettings,
    ShowHideWidget,
}

/// <summary>
/// The user's choices from the settings window, kept in %LOCALAPPDATA%\AgentLine\settings.json.
/// Settings.Current is the one copy everyone reads; the settings window changes it and calls
/// Save, which writes the file and raises Changed so the box can redraw.
/// "Start at login" is not in here: it lives in the registry (StartAtLogin.cs), where Task
/// Manager can change it too.
/// </summary>
public sealed class Settings
{
    // ---- General ----
    public bool ShowWidget { get; set; } = true;
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public TrayClickAction TrayClick { get; set; } = TrayClickAction.OpenSettings;
#if AGENTLINE_LINUX
    /// <summary>
    /// Linux only: whether AgentLine has an icon in the panel's tray. Off by default: the panel
    /// widget and its hover panel do its job, and XFCE's tray has no overflow to tuck it into
    /// (on Windows it starts there, out of the way).
    /// </summary>
    public bool ShowTrayIcon { get; set; } = false;
#endif

    /// <summary>
    /// Which taskbar the widget is on: <see cref="MainTaskbar"/>, <see cref="AllTaskbars"/>, or
    /// a screen's Displays id (the main taskbar while that screen has none).
    /// </summary>
    public string WidgetTaskbar { get; set; } = MainTaskbar;
    /// <summary>The chosen screen's name, to show in the settings while it isn't connected.</summary>
    public string? WidgetTaskbarName { get; set; }

    public const string MainTaskbar = "main";
    public const string AllTaskbars = "all";

    // ---- Widget (the box on the taskbar; the flyout always shows everything) ----
    public WidgetSize WidgetSize { get; set; } = WidgetSize.Full;
    public WidgetBackground WidgetBackground { get; set; } = WidgetBackground.System;
    public bool ShowProject { get; set; } = true;
    public bool ShowModel { get; set; } = true;
    public bool ShowTime { get; set; } = true;
    public bool ShowOtherCount { get; set; } = true;

    // ---- Sessions ----
    /// <summary>Minutes without an update before working/needs-you shows as "quiet"; 0 = never.</summary>
    public int QuietAfterMinutes { get; set; } = 10;
    /// <summary>Whether sessions that were opened but never prompted (IsReady) are shown at all.</summary>
    public bool ShowReadySessions { get; set; } = true;
    /// <summary>Whether a hover panel row opens to the session's full details when the mouse rests on it.</summary>
    public bool ExpandRowsOnHover { get; set; } = true;

    // ---- Notifications (Windows notifications, sent only while the session's window isn't in front) ----
    public bool NotifyNeedsYou { get; set; } = true;
    public bool NotifyFinished { get; set; } = false;
    /// <summary>Whether the notifications play Windows' notification sound.</summary>
    public bool NotifySound { get; set; } = false;

    // ---- About ----
    /// <summary>Whether AgentLine asks GitHub once a day for a newer version (UpdateCheck.cs).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>The choices on offer for QuietAfterMinutes (0 = never).</summary>
    public static readonly int[] QuietChoices = { 5, 10, 15, 30, 0 };

    // ---- Loading and saving ----

    public static readonly string FilePath = Path.Combine(ErrorLog.Folder, "settings.json");

    // snake_case names like the hook's state files, enums as words ("dark"), and a file a
    // person can read. Unknown names in the file (from a newer version) are ignored.
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        WriteIndented = true,
        // Keeps characters such as & as they are (a screen's id has some), not \u0026: the
        // file is for this app and for people reading it, never put into a web page.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The settings in use. Loaded once at startup.</summary>
    public static Settings Current { get; private set; } = Load();

    /// <summary>Raised on the UI thread after Save, so what shows them can follow.</summary>
    public static event Action? Changed;

    // A missing file means defaults. A file that can't be read or parsed (edited by hand and
    // broken, say) also gives defaults, and is logged; it is only overwritten once the user
    // changes a setting.
    private static Settings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new Settings();
            return Parse(File.ReadAllText(FilePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ErrorLog.Write("Reading settings.json", ex, "Using the default settings.");
            return new Settings();
        }
    }

    // Reads settings from JSON text. Values the window can't show (a "quiet after" not on
    // offer, an unknown theme number) are put back to their defaults.
    private static Settings Parse(string json)
    {
        Settings loaded = JsonSerializer.Deserialize<Settings>(json, Json) ?? new Settings();
        var defaults = new Settings();
        if (!QuietChoices.Contains(loaded.QuietAfterMinutes))
            loaded.QuietAfterMinutes = defaults.QuietAfterMinutes;
        if (!Enum.IsDefined(loaded.Theme))
            loaded.Theme = defaults.Theme;
        if (!Enum.IsDefined(loaded.WidgetSize))
            loaded.WidgetSize = defaults.WidgetSize;
        if (!Enum.IsDefined(loaded.WidgetBackground))
            loaded.WidgetBackground = defaults.WidgetBackground;
        if (!Enum.IsDefined(loaded.TrayClick))
            loaded.TrayClick = defaults.TrayClick;
        if (string.IsNullOrWhiteSpace(loaded.WidgetTaskbar))
            loaded.WidgetTaskbar = defaults.WidgetTaskbar;
        return loaded;
    }

    /// <summary>Writes Current to the file and tells everyone that it changed.</summary>
    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(ErrorLog.Folder);
            // Write a temporary file and swap it in, so a crash mid-write can't leave half a file.
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Current, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The choice still applies until AgentLine exits; it just isn't remembered.
            ErrorLog.Write("Saving settings.json", ex);
        }
        Changed?.Invoke();
    }

    // ---- Export, import, reset (About in the settings window) ----

    /// <summary>Writes the settings in use to a file of the user's choice. May throw IOException etc.</summary>
    public static void Export(string path) => File.WriteAllText(path, JsonSerializer.Serialize(Current, Json));

    /// <summary>
    /// Replaces the settings with those in a file exported earlier, and saves them. Throws
    /// InvalidDataException for a file that isn't AgentLine's settings (not JSON, or JSON with
    /// none of the names above), and IOException etc. if it can't be read. Names it leaves out
    /// get their defaults.
    /// </summary>
    public static void Import(string path)
    {
        string json = File.ReadAllText(path);
        Settings imported;
        try
        {
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                bool known = doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.EnumerateObject().Any(p => JsonNames.Contains(p.Name));
                if (!known)
                    throw new InvalidDataException("it has none of AgentLine's settings in it.");
            }
            imported = Parse(json);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("it isn't a settings file (not JSON).", ex);
        }
        Current = imported;
        Save();
    }

    /// <summary>Puts every setting back to its default and saves. Start at login is kept.</summary>
    public static void Reset()
    {
        Current = new Settings();
        Save();
    }

    // The names the settings have in the file (snake_case), to recognise a settings file.
    private static readonly HashSet<string> JsonNames = typeof(Settings).GetProperties()
        .Where(p => p.CanWrite)
        .Select(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name))
        .ToHashSet();

    /// <summary>The "quiet" limit as a time span (never: as long as can be). Not saved.</summary>
    [JsonIgnore]
    public TimeSpan QuietAfter =>
        QuietAfterMinutes > 0 ? TimeSpan.FromMinutes(QuietAfterMinutes) : TimeSpan.MaxValue;
}
