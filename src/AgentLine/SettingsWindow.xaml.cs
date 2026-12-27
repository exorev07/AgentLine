using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;   // WPF-UI has its own; use WPF's

namespace AgentLine;

/// <summary>
/// The settings window: one page of setting cards in sections, with a search box that hides
/// the cards (and sections) that don't match. Each change is saved at once (Settings.Save);
/// there is no OK button, as in Windows' own Settings app. Opened by a left-click on the tray
/// icon or the menu's "Settings"; App keeps at most one open.
/// </summary>
public partial class SettingsWindow : FluentWindow
{
    // Icons are characters of Segoe Fluent Icons, the icon font Windows 11 itself uses, as in
    // the menu. Codes: Microsoft's "Segoe Fluent Icons font" page.
    private const string ViewIcon = "";       // an eye
    private const string PowerIcon = "";      // a power button
    private const string ColorIcon = "";      // a palette
    private const string MouseIcon = "";      // a mouse
    private const string MonitorIcon = "\uE7F4";   // a monitor
    private const string SizeIcon = "\uE73F";      // two arrows pointing in (smaller)
    private const string BackgroundIcon = "\uEF1F";   // a half-filled square (background)
    private const string FolderIcon = "";     // a folder
    private const string RobotIcon = "";      // a robot
    private const string TimerIcon = "";      // a stopwatch
    private const string ListIcon = "";       // a bulleted list
    private const string MoonIcon = "";       // a crescent moon (quiet hours)
    private const string ExpandIcon = "\uE70D";   // a chevron pointing down (opens)
    private const string TabsIcon = "";       // task view (windows side by side)

    private const string BellIcon = "\uEA8F";     // a bell
    private const string DoneIcon = "\uE930";     // a tick in a circle
    private const string SoundIcon = "\uE767";    // a speaker
    private const string FullScreenIcon = "\uE740";   // four corner arrows (full screen)

    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // The window's opening size, as shares of the main screen's free area (owner's pick:
    // 1219 x 950 px on a 1920 x 1200 screen at 125%).
    private const double OpenWidthShare = 0.635;
    private const double OpenHeightShare = 0.83;
    private const double OpenMaxWidth = 1200;   // DIPs

    // One section heading and the cards under it, for the search.
    private sealed record Section(FrameworkElement Heading, List<Card> Cards);
    private sealed record Card(FrameworkElement Control, string SearchText);

    private const string HooksIcon = "";     // a heartbeat line (diagnostics)
    private const string SaveIcon = "";      // a floppy disk
    private const string LogIcon = "";       // a page
    private const string InfoIcon = "";      // an i in a circle
    private const string DeleteIcon = "\uE74D";    // a waste bin
    private const string UpdateIcon = "\uE895";    // two arrows in a circle (sync)

    // About: the hook check's text, refreshed every few seconds while the window is open.
    private TextBlock _hookStatus = null!;
    private readonly System.Windows.Threading.DispatcherTimer _hookTimer =
        new() { Interval = TimeSpan.FromSeconds(5) };

    // About: the Hooks card's result line and its Remove hooks button, which asks to be
    // clicked twice (as Reset does).
    private Note _hooksNote = null!;
    private Wpf.Ui.Controls.Button _removeHooksButton = null!;
    private readonly System.Windows.Threading.DispatcherTimer _removeHooksTimer =
        new() { Interval = TimeSpan.FromSeconds(5) };
    private const string ConfirmRemoveText =
        "Click Confirm remove to take AgentLine's hooks out of Claude Code, Codex and Antigravity.";

    // About: the settings file card's text and the Reset button, which asks to be clicked twice.
    private Note _settingsFileNote = null!;
    private Wpf.Ui.Controls.Button _resetButton = null!;
    private readonly System.Windows.Threading.DispatcherTimer _resetTimer =
        new() { Interval = TimeSpan.FromSeconds(5) };
    private const string LogsText =
        "If something goes wrong, AgentLine writes it to error.log in its folder. Nothing is sent anywhere.";
    private const string SettingsFileText =
        "Save your choices to a file, load them from one, or put them all back to the defaults. "
        + "Start at login is not included.";

    private readonly List<Section> _sections = new();

    // Controls whose value can change from outside this window (the menu, Task Manager).
    private readonly ToggleSwitch _showWidget;
    private readonly ToggleSwitch _startAtLogin;
    private readonly ComboBox _theme;
    private readonly ComboBox _widgetSize;
    private readonly ComboBox _widgetBackground;
    private readonly Note _widgetSizeNote;
    private TextBlock _lastDescription = null!;   // the description of the card AddCard made last
    private readonly ComboBox _trayClick;
    // Show the widget on: the choices on offer (Settings.WidgetTaskbar values and their labels)
    // change as screens and taskbars come and go, so they're rebuilt in Fill.
    private readonly ComboBox _widgetTaskbar = new() { MinWidth = 200 };
    private List<(string Id, string Label, string? Name)> _taskbarChoices = new();
    private readonly Note _taskbarNote;
    private readonly ToggleSwitch _showProject, _showModel, _showTime, _showOtherCount;
    private readonly ComboBox _quietAfter;
    private readonly ToggleSwitch _showReady;
    private readonly ToggleSwitch _expandRows;
    private readonly ToggleSwitch _notifyNeedsYou, _notifyFinished, _notifySound;
    private ToggleSwitch _checkForUpdates = null!;

    // True while the controls are being filled in from the settings, so that doesn't count
    // as the user changing them.
    private bool _filling;

    private readonly SmoothScroll _smoothScroll;

    public SettingsWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {ErrorLog.Version}";
        // Opens at a share of the main screen's free area (the screen without the taskbar), so
        // it looks the same on any screen size or scale. WorkArea is in DIPs; MinWidth/MinHeight
        // in the XAML still apply.
        // Capped so an ultrawide screen doesn't open it mostly empty (the cards stop at 900 DIP).
        Width = Math.Min(SystemParameters.WorkArea.Width * OpenWidthShare, OpenMaxWidth);
        Height = SystemParameters.WorkArea.Height * OpenHeightShare;

        _smoothScroll = new SmoothScroll(Scroller);   // wheel scrolling like Windows Settings

        // ---- General ----
        AddSection("General");
        _showWidget = AddToggle(ViewIcon, "Show the widget",
            "The widget on the taskbar. AgentLine keeps running in the tray while it's off.",
            on => Settings.Current.ShowWidget = on, "widget box hide pause");   // saved by the toggle, which shows or hides it
        RoomBannerButton.Click += (_, _) => AppMenu.OpenInShell("ms-settings:taskbar");
        _startAtLogin = AddToggle(PowerIcon, "Start at login",
            "Start AgentLine when you sign in to Windows. Also in Settings > Apps > Startup.",
            StartAtLogin.Set, "startup boot sign in windows");
        _theme = AddChoice(ColorIcon, "Theme",
            "Colours of the widget, its list, the menu and this window. Follow Windows uses the taskbar's light or dark mode.",
            new[] { "Follow Windows", "Dark", "Light" },
            i => Settings.Current.Theme = (ThemeChoice)i, "dark light mode colour color appearance");
        _trayClick = AddChoice(MouseIcon, "Clicking the tray icon",
            "What a left-click on AgentLine's tray icon does. A right-click always opens the menu.",
            new[] { "Opens settings", "Shows or hides the widget" },
            i => Settings.Current.TrayClick = (TrayClickAction)i, "notification area");

        // ---- Widget ----
        AddSection("Widget", "These choose where the widget sits and what it shows. Hovering it lists every session in full.");
        _widgetTaskbar.SelectionChanged += (_, _) =>
        {
            if (_filling || _widgetTaskbar.SelectedIndex < 0)
                return;
            var (id, _, name) = _taskbarChoices[_widgetTaskbar.SelectedIndex];
            Settings.Current.WidgetTaskbar = id;
            if (name != null)
                Settings.Current.WidgetTaskbarName = name;
            Settings.Save();
        };
        const string taskbarTitle = "Show the widget on";
        const string taskbarText = "The main taskbar is the one with the tray. While the chosen screen has no "
            + "taskbar, the widget uses the main one.";
        _taskbarNote = new Note(AddCard(MonitorIcon, taskbarTitle, taskbarText, _widgetTaskbar,
            "taskbar screen monitor display second multiple all main where"));
        _widgetSize = AddChoice(SizeIcon, "Widget size",
            "Logo only shows just the agent's logo, on a tile that shows its state. Hovering still lists every session.",
            new[] { "Full", "Logo only" },
            i => Settings.Current.WidgetSize = (WidgetSize)i, "small compact minimal icon width");
        _widgetSizeNote = new Note(_lastDescription);
        _widgetBackground = AddChoice(BackgroundIcon, "Widget background",
            "See-through lets the taskbar show through, as Follow Windows does with Transparency effects on. "
            + "Solid while Theme doesn't match the taskbar.",
            new[] { "Follow Windows", "See-through", "Solid" },
            i => Settings.Current.WidgetBackground = (WidgetBackground)i,
            "transparent transparency translucent acrylic mica opacity fill colour color");
        _showProject = AddToggle(FolderIcon, "Project name",
            "The project's folder name, on the second line.",
            on => Settings.Current.ShowProject = on, "folder directory");
        _showModel = AddToggle(RobotIcon, "Model",
            "The model the session uses, such as Opus 5.5 or GPT-6.3 Astra.",
            on => Settings.Current.ShowModel = on, "opus sonnet haiku gpt codex claude");
        _showTime = AddToggle(TimerIcon, "Elapsed time",
            "How long the session has been working, waiting for you, or idle.",
            on => Settings.Current.ShowTime = on, "timer clock duration");
        _showOtherCount = AddToggle(ListIcon, "Count of other sessions",
            "The +N on the right: how many other sessions are open, not counting ones that haven't had a prompt yet.",
            on => Settings.Current.ShowOtherCount = on, "number more plus");

        // ---- Sessions ----
        AddSection("Sessions");
        _quietAfter = AddChoice(MoonIcon, "Mark as quiet after",
            "A session that still says working or waiting but has had no news for this long turns grey: "
            + "it may be out of date, for example after pressing Esc in Antigravity.",
            Settings.QuietChoices.Select(m => m == 0 ? "Never" : $"{m} minutes").ToArray(),
            i => Settings.Current.QuietAfterMinutes = Settings.QuietChoices[i], "stale grey gray idle timeout");
        _showReady = AddToggle(TabsIcon, "Show unused sessions",
            "Claude Code sessions opened but not prompted yet, such as tabs VS Code restores when it starts. "
            + "Codex and Antigravity show a session only from its first prompt.",
            on => Settings.Current.ShowReadySessions = on, "ready new vs code empty codex claude antigravity");
        _expandRows = AddToggle(ExpandIcon, "Show details on hover",
            "In the hover panel, resting the pointer on a session opens it to show the whole action, its folder "
            + "and stats. Off keeps every row compact.",
            on => Settings.Current.ExpandRowsOnHover = on, "expand open details panel flyout compact rows");

        // ---- Notifications ----
        AddSection("Notifications", "Sent only while the session's window isn't in front. Click one to go to the session. "
            + "Windows' Do not disturb holds them back.");
        _notifyNeedsYou = AddToggle(BellIcon, "When a session needs you",
            "It asks for permission, has a question or a plan for you to review.",
            on => Settings.Current.NotifyNeedsYou = on, "notify alert toast permission question waiting");
        _notifyFinished = AddToggle(DoneIcon, "When a session finishes",
            "The agent has finished working on your prompt.",
            on => Settings.Current.NotifyFinished = on, "notify alert toast done complete stop");
        _notifySound = AddToggle(SoundIcon, "Play a sound",
            "Windows' notification sound, with each notification.",
            on => Settings.Current.NotifySound = on, "audio chime ding mute");
        // Windows drops notifications like ours while a full-screen app (a video, a game) is
        // open, when its "full-screen mode" Do not disturb rule is ticked (the default): they
        // don't even reach the notification centre (tested). AgentLine can't get around that
        // rule, so the card explains it and opens the Windows page where it can be unticked.
        const string fullScreenWhere = "Windows hides notifications while an app is full screen. To allow them, go to "
            + "System > Notifications > Turn on do not disturb automatically and untick ";
        const string fullScreenOption = "\"When using an app in full-screen mode\"";
        TextBlock fullScreenText = AddCard(FullScreenIcon, "Full-screen apps", fullScreenWhere + fullScreenOption + ".",
            Buttons(MakeButton("Open Windows settings", () => AppMenu.OpenInShell("ms-settings:notifications"))),
            "fullscreen full screen video youtube movie game do not disturb focus hidden missing windows other apps");
        // The same text again, with the option to untick in bold so it's easy to spot there.
        fullScreenText.Inlines.Clear();
        fullScreenText.Inlines.Add(fullScreenWhere);
        fullScreenText.Inlines.Add(new System.Windows.Documents.Run(fullScreenOption) { FontWeight = FontWeights.SemiBold });
        fullScreenText.Inlines.Add(".");
        new Note(fullScreenText).Info("This lets other apps' notifications through too.");

        AddAbout();

        Fill();
        ApplyTheme();
        LogoImage.Source = LargestIcon();
        Settings.Changed += Fill;         // e.g. "Show the widget" changed in the menu
        Theme.Changed += ApplyTheme;      // light/dark: the window follows the box
        Activated += (_, _) => Fill();    // Task Manager may have changed "Start at login"
        UpdateHookStatus();
        UpdateRoomBanner();
        _hookTimer.Tick += (_, _) =>
        {
            UpdateHookStatus();
            UpdateRoomBanner();
            _filling = true;   // screens and taskbars may have come or gone
            try { FillTaskbarChoices(); } finally { _filling = false; }
        };
        _hookTimer.Start();
        Closed += (_, _) =>
        {
            _smoothScroll.Stop();
            _hookTimer.Stop();
            _resetTimer.Stop();
            _removeHooksTimer.Stop();
            Settings.Changed -= Fill;
            Theme.Changed -= ApplyTheme;
        };
    }

    // The banner at the top of the page, while a crowded taskbar leaves the widget only its
    // logo (amber) or no room at all (crimson), both with a warning sign; see MainWindow.Room. Gone
    // again once there's room. Checked every 5 s. Search never hides it.
    private void UpdateRoomBanner()
    {
        const string help = " Left-aligned taskbar icons or fewer pinned apps may give it some space.";
        WidgetRoom room = ((App)Application.Current).WidgetRoom;
        if (room == WidgetRoom.Enough)
        {
            RoomBanner.Visibility = Visibility.Collapsed;
            return;
        }

        bool hidden = room == WidgetRoom.None;
        string brushKey = hidden ? "AlertBrush" : "NeedsYouBrush";
        RoomBannerIcon.Glyph = "\uE7BA";   // a triangle with !, in both
        RoomBannerTitle.Text = hidden ? "The widget is hidden" : "The widget shows only its logo";
        RoomBannerText.Text = hidden
            ? "Your taskbar has no room left for it, so it stays hidden until there's room." + help
            : "Your taskbar is nearly full. Hover the logo to see your sessions." + help;
        RoomBannerTint.SetResourceReference(Border.BackgroundProperty, brushKey);
        RoomBannerEdge.SetResourceReference(Border.BorderBrushProperty, brushKey);
        RoomBannerIcon.SetResourceReference(FontIcon.ForegroundProperty, brushKey);
        RoomBannerTitle.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        RoomBanner.Visibility = Visibility.Visible;
    }

    // ---- Building the page ----

    // A section heading, with an optional line of explanation under it.
    private void AddSection(string title, string? note = null)
    {
        var heading = new StackPanel { Margin = new Thickness(0, _sections.Count == 0 ? 4 : 24, 0, 8) };
        heading.Children.Add(Text(title, 20, FontWeights.SemiBold, "TextFillColorPrimaryBrush"));
        if (note != null)   // the same size as a card's title
        {
            TextBlock noteText = Text(note, 16, FontWeights.Normal, "TextFillColorSecondaryBrush");
            noteText.Margin = new Thickness(0, 2, 0, 0);
            heading.Children.Add(noteText);
        }
        Cards.Children.Add(heading);
        _sections.Add(new Section(heading, new List<Card>()));
    }

    private ToggleSwitch AddToggle(string icon, string title, string description, Action<bool> changed,
        string keywords = "")
    {
        ToggleSwitch toggle = MakeToggle(changed);
        AddCard(icon, title, description, toggle, keywords);
        return toggle;
    }

    // A toggle that saves the settings when the user flips it (not when Fill sets it).
    private ToggleSwitch MakeToggle(Action<bool> changed)
    {
        var toggle = new ToggleSwitch();
        // Checked/Unchecked also fire when Fill sets the value; _filling tells them apart.
        // (Not Click: accessibility tools such as screen readers flip a toggle without one.)
        RoutedEventHandler handler = (_, _) =>
        {
            if (_filling)
                return;
            changed(toggle.IsChecked == true);
            Settings.Save();   // writes the file and lets the box follow
        };
        toggle.Checked += handler;
        toggle.Unchecked += handler;
        return toggle;
    }

    private ComboBox AddChoice(string icon, string title, string description, string[] choices,
        Action<int> changed, string keywords = "")
    {
        var combo = new ComboBox { ItemsSource = choices, MinWidth = 200 };
        combo.SelectionChanged += (_, _) =>
        {
            if (_filling || combo.SelectedIndex < 0)
                return;
            changed(combo.SelectedIndex);
            Settings.Save();
        };
        AddCard(icon, title, description, combo, keywords + " " + string.Join(" ", choices));
        return combo;
    }

    // Adds a card: icon, title and description on the left, the control on the right. Returns
    // the description's text block, for cards whose text changes (the hook check).
    private TextBlock AddCard(string icon, string title, string description, FrameworkElement? control, string keywords)
    {
        var (header, descriptionText) = CardHeader(title, description);
        // Screen readers name a toggle or a choice box by this; without it they only say
        // "button" or "combo box". (Cards with buttons have none: those carry their own text.)
        if (control is ToggleSwitch or ComboBox)
        {
            System.Windows.Automation.AutomationProperties.SetName(control, title);
            System.Windows.Automation.AutomationProperties.SetHelpText(control, description);
        }
        var card = new CardControl
        {
            Icon = CardIcon(icon),
            Header = header,
            Content = control,
            Margin = new Thickness(0, 0, 0, 4),
        };
        Cards.Children.Add(card);
        _sections[^1].Cards.Add(new Card(card, $"{title} {description} {keywords}"));
        _lastDescription = descriptionText;
        return descriptionText;
    }

    private static (StackPanel Header, TextBlock Description) CardHeader(string title, string description)
    {
        var header = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(Text(title, 16, FontWeights.Normal, "TextFillColorPrimaryBrush"));
        TextBlock descriptionText = Text(description, 14, FontWeights.Normal, "TextFillColorSecondaryBrush");
        header.Children.Add(descriptionText);
        return (header, descriptionText);
    }

    private static FontIcon CardIcon(string icon) => new() { Glyph = icon, FontFamily = IconFont, FontSize = 20 };

    // A plain button (WPF-UI's look) for the About cards.
    private static Wpf.Ui.Controls.Button MakeButton(string text, Action click)
    {
        var button = new Wpf.Ui.Controls.Button { Content = text, Margin = new Thickness(8, 0, 0, 0), MinWidth = 90 };
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>
    /// A line under a card's description for what a button just did: a lavender (i) with the
    /// accent colour for news ("Exported to ..."), an amber warning sign for a problem. Hidden
    /// until there is something to say, so it never mixes with the description itself.
    /// </summary>
    private sealed class Note
    {
        private const string InfoGlyph = "\uE946";      // an i in a circle
        private const string WarningGlyph = "\uE7BA";   // a triangle with !
        // A DockPanel (icon on the left, text filling the rest), not a horizontal StackPanel:
        // that gives the text unlimited width, so a long message ran off instead of wrapping.
        private readonly DockPanel _row = new() { Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
        // Top margin 3 centres the icon on the first line's capital letters (measured: with 1 it
        // sat 2 DIP high). Top-aligned, not centred, so it stays on the first line when the text wraps.
        private readonly FontIcon _icon = new() { FontFamily = IconFont, FontSize = 14, Margin = new Thickness(0, 3, 6, 0),
            VerticalAlignment = VerticalAlignment.Top };
        private readonly TextBlock _text = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap };

        // Adds the (hidden) line under the description.
        public Note(TextBlock description)
        {
            _row.Children.Add(_icon);
            _row.Children.Add(_text);
            ((Panel)description.Parent).Children.Add(_row);
        }

        public string? Text => _row.Visibility == Visibility.Visible ? _text.Text : null;

        public void Info(string text) => Show(InfoGlyph, "AccentBrush", text);

        // News with a link in it: text, the link, then the rest of the sentence.
        public void Info(string before, string link, string after, Action onLink)
        {
            Show(InfoGlyph, "AccentBrush", before);
            var hyperlink = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(link));
            hyperlink.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "AccentBrush");
            hyperlink.Click += (_, _) => onLink();
            _text.Inlines.Add(hyperlink);
            _text.Inlines.Add(after);
        }
        public void Problem(string text) => Show(WarningGlyph, "NeedsYouBrush", text);
        public void Hide() => _row.Visibility = Visibility.Collapsed;

        // Colours are the palette's (Themes/*.xaml), so they follow light and dark.
        private void Show(string glyph, string brushKey, string text)
        {
            _icon.Glyph = glyph;
            _icon.SetResourceReference(FontIcon.ForegroundProperty, brushKey);
            _text.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            _text.Text = text;
            _row.Visibility = Visibility.Visible;
        }
    }

    // Buttons side by side, for a card's right-hand side.
    private static StackPanel Buttons(params UIElement[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (UIElement button in buttons)
            row.Children.Add(button);
        return row;
    }

    // ---- About ----

    private void AddAbout()
    {
        AddSection("About");
        AddUpdateCheck();

        // The hook check: are the agents writing to the state folder? Read from that folder
        // only; see UpdateHookStatus. "Add hooks" adds them for an agent installed after
        // AgentLine (HookSetup, the same edit the installer makes, which reads and edits only
        // the agents' hook settings files); "Remove hooks" takes them out, as uninstalling does.
        _removeHooksButton = MakeButton("Remove hooks", RemoveHooksClicked);
        _hookStatus = AddCard(HooksIcon, "Hooks", "Checking...",
            Buttons(MakeButton("Add hooks", () => AddHooks(_hooksNote)), _removeHooksButton),
            "hook check status state test working install event diagnostics claude code codex antigravity trust add repair setup remove delete");
        _hooksNote = new Note(_hookStatus);
        _removeHooksTimer.Tick += (_, _) => CancelRemoveHooks();

        _resetButton = MakeButton("Reset", ResetClicked);
        _settingsFileNote = new Note(AddCard(SaveIcon, "Settings file", SettingsFileText,
            Buttons(MakeButton("Export", ExportSettings), MakeButton("Import", ImportSettings), _resetButton),
            "export import reset backup restore default save load"));
        _resetTimer.Tick += (_, _) => CancelReset();

        // With nothing logged, View logs says so on the card instead of opening anything.
        Note logsNote = null!;
        logsNote = new Note(AddCard(LogIcon, "Logs", LogsText,
            Buttons(MakeButton("View logs", () =>
                {
                    if (AppMenu.ViewLogs())
                        logsNote.Hide();
                    else
                        logsNote.Info("Nothing logged: AgentLine hasn't run into any problems.");
                }),
                MakeButton("Open folder", () => AppMenu.OpenInShell(ErrorLog.Folder))),
            "error log folder bug crash report"));

        AddCredits();
        AddUninstall();
    }

    // The update check (UpdateCheck.cs): the daily check on or off, and Check now, whose result
    // goes in the card's Note line.
    private void AddUpdateCheck()
    {
        const string title = "Check for updates";
        const string description = "Once a day, AgentLine asks GitHub for its latest version number and sends a "
            + "notification when there's a newer one. Nothing about you or your sessions is sent, and nothing "
            + "is downloaded or installed.";
        _checkForUpdates = MakeToggle(on => Settings.Current.CheckForUpdates = on);
        _checkForUpdates.Margin = new Thickness(16, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(_checkForUpdates, title);
        System.Windows.Automation.AutomationProperties.SetHelpText(_checkForUpdates, description);

        Note note = null!;
        Wpf.Ui.Controls.Button checkNow = null!;
        checkNow = MakeButton("Check now", async () =>
        {
            if (((App)Application.Current).Updates is not UpdateCheck updates)
                return;
            checkNow.IsEnabled = false;
            note.Info("Checking...");
            UpdateCheck.Outcome outcome = await updates.CheckAsync(notify: false);
            checkNow.IsEnabled = true;
            switch (outcome.Result)
            {
                case UpdateCheck.Result.UpToDate:
                    note.Info($"You have the latest version, {UpdateCheck.CurrentVersion}.");
                    break;
                case UpdateCheck.Result.NewVersion:
                    note.Info($"AgentLine {outcome.Version} is available. ", "Open the release page",
                        " to see what's new and download it.", () => AppMenu.OpenInShell(outcome.Url!));
                    break;
                default:
                    note.Problem("Couldn't reach GitHub to check. Try again later.");
                    break;
            }
        });
        note = new Note(AddCard(UpdateIcon, title, description, Buttons(checkNow, _checkForUpdates),
            "update upgrade new version release latest download github network internet online"));
    }

    // Remove hooks asks to be clicked twice: the first click turns the button into "Confirm
    // remove" for a few seconds, as without the hooks the widget stops showing sessions.
    private void RemoveHooksClicked()
    {
        if (!_removeHooksTimer.IsEnabled)
        {
            _removeHooksButton.Content = "Confirm remove";
            _hooksNote.Info(ConfirmRemoveText);
            _removeHooksTimer.Start();
            return;
        }
        CancelRemoveHooks();

        var results = HookSetup.RemoveFromAgents();
        string Names(HookSetup.Outcome o) => JoinNames(results.Where(r => r.Outcome == o).Select(r => r.Agent));

        string failed = Names(HookSetup.Outcome.Failed);
        string removed = Names(HookSetup.Outcome.Removed);
        if (failed.Length > 0)
        {
            string done = removed.Length > 0 ? $"Removed them from {removed}, but couldn't" : "Couldn't";
            _hooksNote.Problem($"{done} remove the hooks from {failed}: its settings file may not be valid "
                + "JSON. The reason is in the log.");
        }
        else if (removed.Length > 0)
        {
            // An open session may go on running the hooks it started with until it's restarted.
            _hooksNote.Info($"Removed the hooks from {removed}. New sessions won't show on the widget "
                + "until you add them again.");
        }
        else
        {
            _hooksNote.Info("There were no AgentLine hooks to remove.");
        }
    }

    private void CancelRemoveHooks()
    {
        _removeHooksTimer.Stop();
        _removeHooksButton.Content = "Remove hooks";
        if (_hooksNote.Text == ConfirmRemoveText)
            _hooksNote.Hide();
    }

    // Adds the hooks for every installed agent and says on the card what happened.
    private static void AddHooks(Note note)
    {
        if (!File.Exists(HookSetup.HookExe))
        {
            note.Problem("The hook program isn't installed: run the AgentLine installer again.");
            return;
        }

        var results = HookSetup.AddForInstalledAgents();
        string Names(HookSetup.Outcome o) => JoinNames(results.Where(r => r.Outcome == o).Select(r => r.Agent));

        string failed = Names(HookSetup.Outcome.Failed);
        if (failed.Length > 0)
        {
            note.Problem($"Couldn't add the hooks for {failed}: its settings file may not be valid JSON. "
                + "The reason is in the log.");
            return;
        }
        string added = Names(HookSetup.Outcome.Added);
        string there = Names(HookSetup.Outcome.AlreadyThere);
        if (added.Length > 0)
        {
            string text = $"Added the hooks for {added}. Restart any open sessions.";
            if (results.Contains(("Codex", HookSetup.Outcome.Added)))
                text += " When Codex asks about AgentLine's hooks, choose Trust all.";
            note.Info(text);
        }
        else if (there.Length > 0)
        {
            note.Info($"The hooks are already set up for {there}.");
        }
        else
        {
            note.Problem("None of Claude Code, Codex and Antigravity seems to be installed for this Windows account.");
        }
    }

    // "Claude Code", "Claude Code and Codex", "Claude Code, Codex and Antigravity".
    private static string JoinNames(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count <= 1 ? string.Concat(list) : string.Join(", ", list.SkipLast(1)) + " and " + list[^1];
    }

    // The installer's uninstaller, the one Settings > Apps runs. Inno Setup puts it next to
    // the exe. A dev build or an install.ps1 copy has none, so the card isn't added there
    // (install.ps1 -Uninstall removes those).
    private static string Uninstaller => Path.Combine(AppContext.BaseDirectory, "unins000.exe");

    // Starts the uninstaller as Settings > Apps would. Its own "Are you sure?" dialog is the
    // confirmation, so one click here is enough. If the user goes on, it closes AgentLine,
    // removes the hooks and deletes the app and its data (installer/AgentLine.iss).
    private void AddUninstall()
    {
        if (!File.Exists(Uninstaller))
            return;
        Note note = null!;
        TextBlock description = AddCard(DeleteIcon, "Uninstall AgentLine",
            "Removes AgentLine, its settings and logs from this computer. "
            + "The same as uninstalling it in Settings > Apps; you'll be asked to confirm.",
            Buttons(MakeButton("Uninstall", () =>
            {
                // A broken file made Windows show an error dialog of its own ("Unsupported
                // 16-Bit Application") before the start failed here (tested). The error mode
                // turns that off for this thread, so the note below is the only message.
                // A second uninstaller can't open the first one's files: it showed "Error 32 ...
                // Cannot uninstall" and kept unins000.exe in use, so the folder was left behind
                // (tested by pressing twice). So while ours is still running, don't start another.
                if (_uninstaller is { HasExited: false })
                {
                    note.Info("The uninstaller is already open.");
                    return;
                }
                SetThreadErrorMode(SemFailCriticalErrors, out uint oldMode);
                try
                {
                    // Started directly, not through the shell: it needs no admin rights (a
                    // per-user install). The working folder is the temp folder so it doesn't
                    // hold on to the app folder it's about to delete.
                    _uninstaller = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Uninstaller)
                        { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
                    note.Hide();
                }
                catch (Exception ex)
                {
                    ErrorLog.Write("Starting the uninstaller", ex);   // the details go to the log
                    note.Problem("Couldn't start the uninstaller. Uninstall AgentLine in Settings > Apps instead.");
                }
                finally
                {
                    SetThreadErrorMode(oldMode, out _);
                }
            })),
            "uninstall remove delete hooks claude code codex antigravity");
        // Always shown, so nobody holds back for fear of a broken agent setup. Made first, so
        // it sits above the line for button results.
        new Note(description).Info("Its hooks are taken out of Claude Code, Codex and Antigravity too. Your own hooks stay.");
        note = new Note(description);
    }

    // The uninstaller started from settings, if any (static: also across reopened windows).
    // unins000.exe keeps running until the uninstall is over or answered No (it waits for
    // the copy of itself it runs from temp).
    private static System.Diagnostics.Process? _uninstaller;

    private const uint SemFailCriticalErrors = 0x0001;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetThreadErrorMode(uint newMode, out uint oldMode);

    // Licences and credits, folded away in an expander card.
    private void AddCredits()
    {
        var list = new StackPanel();
        void Credit(string name, string text, string? licenceFile)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var (header, _) = CardHeader(name, text);
            row.Children.Add(header);
            // The .NET licence ships only with the installer's self-contained build.
            if (licenceFile != null && File.Exists(LicencePath(licenceFile)))
            {
                Wpf.Ui.Controls.Button button = MakeButton("Licence", () => AppMenu.OpenInShell(LicencePath(licenceFile)));
                button.Margin = new Thickness(16, 0, 0, 0);
                Grid.SetColumn(button, 1);
                row.Children.Add(button);
            }
            list.Children.Add(row);
        }

        Credit("AgentLine", "Free and open source under the MIT License.", "AgentLine-LICENSE.txt");
        Credit("WPF-UI", "Windows 11 style controls for this window. MIT License, by Leszek Pomianowski "
            + "and WPF UI contributors.", "WPF-UI-LICENSE.txt");
        Credit("JetBrains Mono", "The font of the second line: project, model and time. SIL Open Font License 1.1, by The JetBrains "
            + "Mono Project Authors.", "JetBrainsMono-OFL.txt");
        Credit(".NET", "The runtime AgentLine is built on (WPF included), installed with it. MIT License, "
            + "by the .NET Foundation and contributors.", "DotNet-LICENSE.txt");
        Credit("Segoe Fluent Icons", "Windows' own icon font, for the icons in the menu and in this window.", null);
        Credit("Claude Code logo", "Shown for Claude Code sessions; a trademark of Anthropic. AgentLine is an independent "
            + "project, not made or endorsed by Anthropic. Shape data from LobeHub's icon set (MIT).", null);
        Credit("Codex logo", "Shown for Codex sessions; a trademark of OpenAI. AgentLine is not made or endorsed "
            + "by OpenAI. Shape data from LobeHub's icon set (MIT).", null);
        Credit("Antigravity logo", "Shown for Antigravity sessions; a trademark of Google LLC. AgentLine is not made or "
            + "endorsed by Google. Shape data from LobeHub's icon set (MIT).", null);

        const string title = "Licences and credits";
        const string description = "Software, fonts and logos AgentLine uses.";
        var expander = new CardExpander
        {
            Icon = CardIcon(InfoIcon),
            Header = CardHeader(title, description).Header,
            Content = list,
            Margin = new Thickness(0, 0, 0, 4),
        };
        SmoothExpander.Attach(expander, _smoothScroll);   // opens and closes as evenly as Windows' expanders
        Cards.Children.Add(expander);
        _sections[^1].Cards.Add(new Card(expander,
            $"{title} {description} license licence credits trademark anthropic openai codex font mit ofl open source wpf-ui jetbrains .net dotnet runtime"));
    }

    // The licence files are installed next to the exe (AgentLine.csproj).
    private static string LicencePath(string file) =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "Licenses", file);

    // Shows when each agent last wrote a state file, so a user can tell whether the hooks
    // are installed and running. Reads only AgentLine's own state folder. The files of
    // sessions that have ended are deleted, so with nothing open there is no "last event".
    private void UpdateHookStatus()
    {
        bool testing = Environment.GetEnvironmentVariable("AGENTLINE_STATE_DIR") is { Length: > 0 };
        if (!testing && !File.Exists(HookSetup.HookExe))
        {
            _hookStatus.Text = "The hook program isn't installed: run the AgentLine installer again "
                + "to add it, then restart Claude Code, Codex or Antigravity.";
            return;
        }

        var sessions = new List<SessionState>();
        try
        {
            if (Directory.Exists(SessionState.FolderPath))
            {
                foreach (string file in Directory.EnumerateFiles(SessionState.FolderPath, "*.json"))
                {
                    if (SessionState.TryLoad(file) is SessionState s && s.UpdatedAt != null)
                        sessions.Add(s);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Folder vanished mid-listing: treat as empty until the next check.
        }

        if (sessions.Count == 0)
        {
            _hookStatus.Text = "No Claude Code, Codex or Antigravity session is open. Start one and its last event shows here. "
                + "A session that was already open when the hooks were installed needs a restart. "
                + "Codex asks once to trust AgentLine's hooks: choose Trust all.";
            return;
        }

        // "Last event from Claude Code: 2 min ago, Codex: just now (3 sessions open)."
        var now = DateTimeOffset.UtcNow;
        string perAgent = string.Join(", ", sessions
            .GroupBy(s => s.AgentName)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}: {Ago(now - g.Max(s => s.UpdatedAt!.Value))}"));
        string open = sessions.Count == 1 ? "1 session open" : $"{sessions.Count} sessions open";
        _hookStatus.Text = $"Last event from {perAgent} ({open}).";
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

    private void ExportSettings()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export AgentLine settings",
            FileName = $"AgentLine settings {DateTime.Now:yyyy-MM-dd}.json",   // the date tells several apart, sorts by name
            Filter = "Settings file (*.json)|*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            Settings.Export(dialog.FileName);
            _settingsFileNote.Info($"Exported to {Path.GetFileName(dialog.FileName)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _settingsFileNote.Problem($"Couldn't export: {ex.Message}");
        }
    }

    private void ImportSettings()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import AgentLine settings",
            Filter = "Settings file (*.json)|*.json|All files (*.*)|*.*",
            InitialDirectory = DownloadsFolder(),   // where a settings file someone shared lands
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            Settings.Import(dialog.FileName);   // Changed then refills this window and the box follows
            _settingsFileNote.Info($"Imported from {Path.GetFileName(dialog.FileName)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _settingsFileNote.Problem($"Couldn't import: {ex.Message}");
        }
    }

    // The Downloads folder. .NET has no name for it (Environment.SpecialFolder lacks it) and
    // the user can move it, so ask Windows (SHGetKnownFolderPath). The home folder if that fails.
    private static string DownloadsFolder()
    {
        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");   // FOLDERID_Downloads
        if (SHGetKnownFolderPath(downloads, 0, IntPtr.Zero, out IntPtr path) == 0)
        {
            try
            {
                return System.Runtime.InteropServices.Marshal.PtrToStringUni(path) ?? "";
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeCoTaskMem(path);   // Windows allocated it
            }
        }
        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id,
        uint flags, IntPtr token, out IntPtr path);

    // Reset asks to be clicked twice: the first click turns the button into "Confirm reset" for a
    // few seconds.
    private void ResetClicked()
    {
        if (!_resetTimer.IsEnabled)
        {
            _resetButton.Content = "Confirm reset";
            _settingsFileNote.Info("Click Confirm reset to put every setting back to its default.");
            _resetTimer.Start();
            return;
        }
        CancelReset();
        Settings.Reset();
        _settingsFileNote.Info("Every setting is back to its default.");
    }

    private void CancelReset()
    {
        _resetTimer.Stop();
        _resetButton.Content = "Reset";
        if (_settingsFileNote.Text?.StartsWith("Click Confirm reset") == true)
            _settingsFileNote.Hide();
    }

    private static TextBlock Text(string text, double size, FontWeight weight, string brushKey)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        return block;
    }

    // ---- Keeping it up to date ----

    // Sets every control from the current settings.
    private void Fill()
    {
        _filling = true;
        try
        {
            Settings s = Settings.Current;
            _showWidget.IsChecked = s.ShowWidget;
            _startAtLogin.IsChecked = StartAtLogin.IsOn;
            _theme.SelectedIndex = (int)s.Theme;
            _trayClick.SelectedIndex = (int)s.TrayClick;
            FillTaskbarChoices();
            _widgetSize.SelectedIndex = (int)s.WidgetSize;
            _widgetBackground.SelectedIndex = (int)s.WidgetBackground;
            UpdatePartCards();
            _showProject.IsChecked = s.ShowProject;
            _showModel.IsChecked = s.ShowModel;
            _showTime.IsChecked = s.ShowTime;
            _showOtherCount.IsChecked = s.ShowOtherCount;
            _quietAfter.SelectedIndex = Array.IndexOf(Settings.QuietChoices, s.QuietAfterMinutes);
            _showReady.IsChecked = s.ShowReadySessions;
            _expandRows.IsChecked = s.ExpandRowsOnHover;
            _notifyNeedsYou.IsChecked = s.NotifyNeedsYou;
            _notifyFinished.IsChecked = s.NotifyFinished;
            _notifySound.IsChecked = s.NotifySound;
            _checkForUpdates.IsChecked = s.CheckForUpdates;
        }
        finally
        {
            _filling = false;
        }
    }

    // The project, model, time and +N cards only apply to the full widget: greyed out (their
    // values kept) while Widget size is Logo only, with a note saying why.
    private void UpdatePartCards()
    {
        bool full = Settings.Current.WidgetSize == WidgetSize.Full;
        foreach (ToggleSwitch toggle in new[] { _showProject, _showModel, _showTime, _showOtherCount })
            if (toggle.Parent is CardControl card)   // the toggle is the card's content
            {
                card.IsEnabled = full;
                // A disabled card greys only its toggle; fade the icon and text too, so the
                // whole card reads as not in use (like Windows Settings).
                double opacity = full ? 1 : 0.45;
                if (card.Header is UIElement header)
                    header.Opacity = opacity;
                if (card.Icon is UIElement icon)
                    icon.Opacity = opacity;
            }
        if (full)
            _widgetSizeNote.Hide();
        else if (_widgetSizeNote.Text == null)
            _widgetSizeNote.Info("Project name, model, elapsed time and the count of other sessions apply to the full widget.");
    }

    // Show the widget on: main, all, and each other screen that has a taskbar, named by its
    // monitor and where it sits next to the main screen. A chosen screen that isn't there now
    // stays in the list, so the choice can be seen (and is kept for when it's back).
    private void FillTaskbarChoices()
    {
        if (_widgetTaskbar.IsDropDownOpen)
            return;   // not while the user is picking; the next refresh catches up
        List<Taskbar.Info> taskbars = Taskbar.FindAll();
        var choices = new List<(string Id, string Label, string? Name)>
        {
            (Settings.MainTaskbar, "Main taskbar", null),
            (Settings.AllTaskbars, "All taskbars", null),
        };
        if (taskbars.Count > 0)
        {
            Taskbar.Info main = taskbars[0];   // FindAll lists the main taskbar first
            foreach (Taskbar.Info other in taskbars.Where(t => !t.IsMain))
            {
                if (Displays.Of(other.MonitorHandle) is Displays.Display display && choices.All(c => c.Id != display.Id))
                    choices.Add((display.Id, $"{display.Name} ({Side(other.Monitor, main.Monitor)})", display.Name));
            }
        }
        string chosen = Settings.Current.WidgetTaskbar;
        if (choices.All(c => c.Id != chosen))
            choices.Add((chosen, $"{Settings.Current.WidgetTaskbarName ?? "A screen"} (no taskbar)", null));

        // Only touch the list when it changed, so an open window doesn't flicker every refresh.
        if (!choices.Select(c => c.Label).SequenceEqual(_taskbarChoices.Select(c => c.Label)))
        {
            _taskbarChoices = choices;
            _widgetTaskbar.ItemsSource = choices.Select(c => c.Label).ToList();
        }
        _widgetTaskbar.SelectedIndex = choices.FindIndex(c => c.Id == chosen);
        // A screen without a taskbar: Windows shows one on every screen only when asked to.
        // Set only when that changes, so the link isn't rebuilt under the mouse every refresh.
        bool missing = taskbars.Count > 0 && Displays.Count > taskbars.Count;
        if (missing && _taskbarNote.Text == null)
            _taskbarNote.Info("A screen has no taskbar. To give every screen one, turn on Show my taskbar on all "
                + "displays in ", "Windows' taskbar settings", ", under Taskbar behaviors.",
                () => AppMenu.OpenInShell("ms-settings:taskbar"));
        else if (!missing)
            _taskbarNote.Hide();
    }

    // Where a screen sits next to the main one: the direction its centre is furthest off in.
    private static string Side(Taskbar.Rect screen, Taskbar.Rect main)
    {
        double dx = (screen.Left + screen.Right - main.Left - main.Right) / 2.0;
        double dy = (screen.Top + screen.Bottom - main.Top - main.Bottom) / 2.0;
        if (Math.Abs(dx) >= Math.Abs(dy))
            return dx >= 0 ? "right" : "left";
        return dy >= 0 ? "below" : "above";
    }

    // WPF-UI's light or dark colours to match the box (Theme.IsLight), with AgentLine's lavender
    // as the accent (toggles, focus lines) instead of Windows' accent colour.
    private void ApplyTheme()
    {
        ApplicationTheme theme = Theme.IsLight ? ApplicationTheme.Light : ApplicationTheme.Dark;

        // Swap WPF-UI's colour dictionary in this window's resources.
        var dictionaries = Resources.MergedDictionaries;
        for (int i = 0; i < dictionaries.Count; i++)
        {
            if (dictionaries[i] is Wpf.Ui.Markup.ThemesDictionary)
                dictionaries[i] = new Wpf.Ui.Markup.ThemesDictionary { Theme = theme };
        }

        // The accent: WPF-UI's own resource keys, set in this window's resources (they come
        // before the theme's defaults). Every shade is the palette's lavender, which is already
        // chosen to read well on its light or dark background; hover/pressed shades fade it.
        Color accent = ((SolidColorBrush)FindResource("AccentBrush")).Color;
        foreach (string key in new[] { "SystemAccentColor", "SystemAccentColorPrimary",
                     "SystemAccentColorSecondary", "SystemAccentColorTertiary" })
            Resources[key] = accent;
        Brush Shade(double opacity)
        {
            var brush = new SolidColorBrush(accent) { Opacity = opacity };
            brush.Freeze();
            return brush;
        }
        foreach (string key in new[] { "SystemAccentColorPrimaryBrush", "SystemAccentColorSecondaryBrush",
                     "SystemAccentColorTertiaryBrush", "AccentFillColorDefaultBrush",
                     "AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush",
                     "AccentTextFillColorTertiaryBrush", "SystemFillColorAttentionBrush" })
            Resources[key] = Shade(1);
        Resources["AccentFillColorSecondaryBrush"] = Shade(0.9);
        Resources["AccentFillColorTertiaryBrush"] = Shade(0.8);
        Resources["AccentFillColorSelectedTextBackgroundBrush"] = Shade(1);

        // The toggle switch has brushes of its own for "on", including under the mouse and
        // while pressed; left to WPF-UI they went near-invisible on hover. The knob is dark on
        // the lavender in the dark theme and white in the light one, as in Windows' Settings.
        Resources["ToggleSwitchFillOn"] = Shade(1);
        Resources["ToggleSwitchFillOnPointerOver"] = Shade(0.9);
        Resources["ToggleSwitchFillOnPressed"] = Shade(0.8);
        var knob = (Brush)FindResource("ToggleKnobOnBrush");
        foreach (string key in new[] { "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver",
                     "ToggleSwitchKnobFillOnPressed" })
            Resources[key] = knob;

        // Mica and the title bar's dark or light mode. Needs the native window, so before it
        // exists this waits for SourceInitialized.
        if (IsLoaded || new System.Windows.Interop.WindowInteropHelper(this).Handle != IntPtr.Zero)
            WindowBackgroundManager.UpdateBackground(this, theme, WindowBackdropType.Mica);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTheme();   // now that the window exists: Mica and title bar in the right mode
    }

    // The app icon holds the logo at several sizes; WPF would pick a small one and blur it
    // when scaled up, so take the largest.
    private static ImageSource LargestIcon()
    {
        var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
            new Uri("pack://application:,,,/Assets/Icons/AgentLine.ico"),
            System.Windows.Media.Imaging.BitmapCreateOptions.None,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        return decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
    }

    // ---- Search ----

    // Hides the cards that don't contain every typed word, and sections left empty.
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string[] words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool any = false;
        foreach (Section section in _sections)
        {
            bool sectionShown = false;
            foreach (Card card in section.Cards)
            {
                bool match = words.All(w => card.SearchText.Contains(w, StringComparison.OrdinalIgnoreCase));
                card.Control.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                sectionShown |= match;
            }
            section.Heading.Visibility = sectionShown ? Visibility.Visible : Visibility.Collapsed;
            any |= sectionShown;
        }
        NoMatches.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }
}
