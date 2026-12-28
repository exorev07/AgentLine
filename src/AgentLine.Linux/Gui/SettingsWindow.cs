using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace AgentLine;

/// <summary>
/// The settings, a first version of the Windows app's settings window: General, Widget,
/// Sessions, Notifications and About, saved as soon as they change, in the same settings.json
/// with the same keys (Settings.cs, shared). Left out because they have no meaning on Linux:
/// which taskbar the widget is on, the see-through background, the update check (no network code
/// on Linux yet), export/import/reset and uninstall (install.sh --uninstall). Added for Linux:
/// whether to show the tray icon (off by default; XFCE's tray has no overflow).
/// </summary>
public sealed class SettingsWindow : Window
{
    private readonly Gui.App _app;
    private TextBlock? _hookStatus;
    private Button? _removeHooks;
    private bool _removeArmed;
    // Built once; a change of a setting (here, or from the menu) updates the controls in place,
    // so the page keeps its scroll position and focus. Only a change of palette draws it anew.
    private readonly List<Action> _refresh = new();
    private bool _updating;
    private bool? _builtDark;
    private ScrollViewer? _scroll;

    public SettingsWindow(Gui.App app)
    {
        _app = app;
        Title = "AgentLine settings";
        Width = 600;
        Height = 700;
        MinWidth = 480;
        Build();
        Settings.Changed += Rebuild;
        Closed += (_, _) => Settings.Changed -= Rebuild;
    }

    private void Rebuild()
    {
        if (_builtDark != Palette.Current.IsDark)
        {
            Vector offset = _scroll?.Offset ?? default;
            Build();
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_scroll != null) _scroll.Offset = offset; },
                Avalonia.Threading.DispatcherPriority.Loaded);
            return;
        }
        _updating = true;
        try { foreach (Action refresh in _refresh) refresh(); }
        finally { _updating = false; }
        if (_hookStatus != null) _hookStatus.Text = HookStatus();
    }

    private void Build()
    {
        Palette palette = Palette.Current;
        _builtDark = palette.IsDark;
        _refresh.Clear();
        RequestedThemeVariant = palette.IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
        Background = Views.Brush(palette, "BoxBrush");
        var page = new StackPanel { Margin = new Thickness(24, 16, 24, 24), Spacing = 6 };

        page.Children.Add(new TextBlock
        {
            Text = "AgentLine",
            FontSize = 22,
            FontWeight = FontWeight.SemiBold,
            Foreground = Views.Brush(palette, "AccentBrush"),
        });

        Section(page, palette, "General");
        Toggle(page, palette, "Show the widget", "In the panel, through the Generic Monitor plugin.",
            () => Settings.Current.ShowWidget, on => { Settings.Current.ShowWidget = on; Settings.Save(); });
        Toggle(page, palette, "Start at login", "Starts AgentLine when you log in (~/.config/autostart).",
            () => Autostart.IsOn, on => { Autostart.Set(on); _app.RefreshMenu(); });
        Toggle(page, palette, "Show the tray icon", "AgentLine's icon in the panel's tray, with the menu on a right-click. The menu is also a right-click away in the session list.",
            () => Settings.Current.ShowTrayIcon, on => { Settings.Current.ShowTrayIcon = on; Settings.Save(); });
        Choice(page, palette, "Clicking the tray icon", "What a left-click on AgentLine's tray icon does.",
            new[] { "Opens settings", "Shows or hides the widget" }, () => (int)Settings.Current.TrayClick,
            i => { Settings.Current.TrayClick = (TrayClickAction)i; Settings.Save(); });
        Choice(page, palette, "Theme", "Follow the system (the desktop's GTK theme), or always dark or light.",
            new[] { "Follow the system", "Dark", "Light" }, () => (int)Settings.Current.Theme,
            i => { Settings.Current.Theme = (ThemeChoice)i; Settings.Save(); });

        Section(page, palette, "Widget");
        Choice(page, palette, "Widget size", "The logo and two lines of text, or just the logo in its state colour.",
            new[] { "Full", "Logo only" }, () => (int)Settings.Current.WidgetSize,
            i => { Settings.Current.WidgetSize = (WidgetSize)i; Settings.Save(); });
        Toggle(page, palette, "Project name", null, () => Settings.Current.ShowProject, on => { Settings.Current.ShowProject = on; Settings.Save(); });
        Toggle(page, palette, "Model", null, () => Settings.Current.ShowModel, on => { Settings.Current.ShowModel = on; Settings.Save(); });
        Toggle(page, palette, "Elapsed time", null, () => Settings.Current.ShowTime, on => { Settings.Current.ShowTime = on; Settings.Save(); });
        Toggle(page, palette, "+N other sessions", null, () => Settings.Current.ShowOtherCount, on => { Settings.Current.ShowOtherCount = on; Settings.Save(); });

        Section(page, palette, "Sessions");
        Choice(page, palette, "Mark as quiet after", "A working or waiting session with no update for this long turns grey.",
            Settings.QuietChoices.Select(m => m == 0 ? "Never" : $"{m} minutes").ToArray(),
            () => Math.Max(0, Array.IndexOf(Settings.QuietChoices, Settings.Current.QuietAfterMinutes)),
            i => { Settings.Current.QuietAfterMinutes = Settings.QuietChoices[i]; Settings.Save(); });
        Toggle(page, palette, "Show unused sessions", "Sessions opened but not prompted yet. Listed last, and not counted in +N.",
            () => Settings.Current.ShowReadySessions, on => { Settings.Current.ShowReadySessions = on; Settings.Save(); });

        Section(page, palette, "Notifications");
        Toggle(page, palette, "When a session needs you", "Not while its window is in front.",
            () => Settings.Current.NotifyNeedsYou, on => { Settings.Current.NotifyNeedsYou = on; Settings.Save(); });
        Toggle(page, palette, "When a session finishes", null,
            () => Settings.Current.NotifyFinished, on => { Settings.Current.NotifyFinished = on; Settings.Save(); });
        Toggle(page, palette, "Play a sound", null,
            () => Settings.Current.NotifySound, on => { Settings.Current.NotifySound = on; Settings.Save(); });

        Section(page, palette, "About");
        Note(page, palette, $"AgentLine {ErrorLog.Version} for Linux.");
        _hookStatus = Note(page, palette, HookStatus());
        var hookButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var addHooks = new Button { Content = "Add hooks" };
        addHooks.Click += (_, _) =>
        {
            _hookStatus!.Text = Outcomes(HookSetup.AddForInstalledAgents());
        };
        // Two clicks to remove, the second within a few seconds; it keeps its width when it asks,
        // so the buttons beside it don't move under the pointer.
        _removeHooks = new Button { Content = "Remove hooks", MinWidth = 180, HorizontalContentAlignment = HorizontalAlignment.Center };
        var disarm = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        disarm.Tick += (_, _) =>
        {
            disarm.Stop();
            _removeArmed = false;
            _removeHooks!.Content = "Remove hooks";
        };
        _removeHooks.Click += (_, _) =>
        {
            if (!_removeArmed)
            {
                _removeArmed = true;
                _removeHooks!.Content = "Click again to remove";
                disarm.Start();
                return;
            }
            disarm.Stop();
            _removeArmed = false;
            _removeHooks!.Content = "Remove hooks";
            _hookStatus!.Text = Outcomes(HookSetup.RemoveFromAgents());
        };
        var logs = new Button { Content = "View logs" };
        logs.Click += (_, _) => _app.ViewLogs();
        hookButtons.Children.Add(addHooks);
        hookButtons.Children.Add(_removeHooks);
        hookButtons.Children.Add(logs);
        page.Children.Add(hookButtons);

        Note(page, palette, "Licences and credits");
        var licences = new StackPanel { Spacing = 2 };
        foreach ((string text, string target) in new[]
        {
            ("AgentLine (MIT)", Gui.App.RepositoryUrl + "/blob/main/LICENSE"),
            ("JetBrains Mono (SIL Open Font License 1.1)", "https://github.com/JetBrains/JetBrainsMono/blob/master/OFL.txt"),
            ("Avalonia (MIT)", "https://github.com/AvaloniaUI/Avalonia/blob/master/licence.md"),
            ("Tmds.DBus (MIT)", "https://github.com/tmds/Tmds.DBus/blob/main/LICENSE"),
            ("Claude, OpenAI and Antigravity logos: trademarks of Anthropic, OpenAI and Google, not covered by AgentLine's licence", Gui.App.RepositoryUrl + "#licence-and-credits"),
        })
        {
            var link = new Button
            {
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                Background = Brushes.Transparent,
                Padding = new Thickness(0, 2),
                Foreground = Views.Brush(palette, "AccentBrush"),
            };
            link.Click += (_, _) => Gui.App.Open(target);
            licences.Children.Add(link);
        }
        page.Children.Add(licences);

        _scroll = new ScrollViewer { Content = page };
        Content = _scroll;
    }

    // "Claude Code: added. Codex: not installed. ..."
    private static string Outcomes(IReadOnlyList<(string Agent, HookSetup.Outcome Outcome)> results) =>
        string.Join(" ", results.Select(r => $"{r.Agent}: {Outcome(r.Outcome)}."));

    private static string Outcome(HookSetup.Outcome o) => o switch
    {
        HookSetup.Outcome.Added => "added",
        HookSetup.Outcome.AlreadyThere => "already there",
        HookSetup.Outcome.Removed => "removed",
        HookSetup.Outcome.NoneThere => "none there",
        HookSetup.Outcome.NotInstalled => "not installed",
        _ => "failed (see the log)",
    };

    // The Windows app's hook check: when each agent last wrote a state file.
    private static string HookStatus()
    {
        bool testing = Environment.GetEnvironmentVariable("AGENTLINE_STATE_DIR") is { Length: > 0 };
        if (!testing && !File.Exists(HookSetup.HookExe))
            return "The hook program isn't installed: run install.sh again to add it, then restart Claude Code, Codex or Antigravity.";
        List<SessionState> sessions = Sessions.Load(clearDead: false).Where(s => s.UpdatedAt != null).ToList();
        if (sessions.Count == 0)
            return "No Claude Code, Codex or Antigravity session is open. Start one and its last event shows here. "
                + "A session that was already open when the hooks were installed needs a restart. "
                + "Codex asks once to trust AgentLine's hooks: choose Trust all.";
        var now = DateTimeOffset.UtcNow;
        string perAgent = string.Join(", ", sessions
            .GroupBy(s => s.AgentName)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}: {Ago(now - g.Max(s => s.UpdatedAt!.Value))}"));
        string open = sessions.Count == 1 ? "1 session open" : $"{sessions.Count} sessions open";
        return $"Last event from {perAgent} ({open}).";
    }

    private static string Ago(TimeSpan span) => span.TotalMinutes switch
    {
        < 1 => "just now",
        < 2 => "1 min ago",
        < 60 => $"{(int)span.TotalMinutes} min ago",
        < 120 => "1 hour ago",
        < 48 * 60 => $"{(int)span.TotalHours} hours ago",
        _ => $"{(int)span.TotalDays} days ago",
    };

    private static void Section(Panel page, Palette palette, string title) =>
        page.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 14, 0, 2),
            Foreground = Views.Brush(palette, "PrimaryTextBrush"),
        });

    private static TextBlock Note(Panel page, Palette palette, string text)
    {
        var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Views.Brush(palette, "SecondaryTextBrush") };
        page.Children.Add(note);
        return note;
    }

    // A card: the title (and a line of explanation) on the left, the control on the right.
    private static void Card(Panel page, Palette palette, string title, string? description, Control control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Foreground = Views.Brush(palette, "PrimaryTextBrush") });
        if (description != null)
            text.Children.Add(new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Views.Brush(palette, "SecondaryTextBrush") });
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        page.Children.Add(new Border
        {
            Background = Views.Brush(palette, "RaisedBrush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10),
            Child = grid,
        });
    }

    private void Toggle(Panel page, Palette palette, string title, string? description, Func<bool> get, Action<bool> set)
    {
        var toggle = new ToggleSwitch { IsChecked = get(), OnContent = "", OffContent = "" };
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (!_updating) set(toggle.IsChecked == true);
        };
        _refresh.Add(() => toggle.IsChecked = get());
        Card(page, palette, title, description, toggle);
    }

    private void Choice(Panel page, Palette palette, string title, string description, string[] items, Func<int> get, Action<int> set)
    {
        var box = new ComboBox { ItemsSource = items, SelectedIndex = get(), MinWidth = 170 };
        box.SelectionChanged += (_, _) =>
        {
            if (!_updating && box.SelectedIndex >= 0) set(box.SelectedIndex);
        };
        _refresh.Add(() => box.SelectedIndex = get());
        Card(page, palette, title, description, box);
    }
}
