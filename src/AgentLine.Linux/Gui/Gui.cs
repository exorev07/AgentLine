using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace AgentLine;

/// <summary>
/// The app with no arguments: one copy per user (a second start takes over, Instance.cs). It
/// reads the state folder once a second and whenever it changes, clears away the files of
/// sessions whose agent has gone (as SessionStore does), and keeps up to date:
///   - the tray icon, only when "Show the tray icon" is on (off by default: XFCE's tray has no
///     overflow to tuck it into, as Windows has): AgentLine's own icon, as on Windows, never the
///     agents' logos; a left click does what the TrayClick setting says (open the settings, or
///     show or hide the widget), a right click opens the menu (AppMenu's items);
///   - the hover panel while it's open;
///   - notifications (Notifier).
/// The panel widget itself is drawn by XFCE's Generic Monitor running `agentline status
/// --genmon`; clicking it runs `agentline flyout`, which reaches this app through the socket.
/// The menu is also a right-click away anywhere in the hover panel (as on the Windows widget),
/// and the applications menu's AgentLine entry opens the settings (`agentline settings`).
/// </summary>
public static class Gui
{
    /// <summary>When set, the app opens its settings once it has started (agentline settings).</summary>
    private static bool _openSettings;

    public static int Run(bool openSettings = false)
    {
        _openSettings = openSettings;
        if (Environment.GetEnvironmentVariable("DISPLAY") is not { Length: > 0 }
            && Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is not { Length: > 0 })
        {
            Console.Error.WriteLine("No display to show AgentLine on. For the console commands, see: agentline --help");
            return 1;
        }
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(Array.Empty<string>(), ShutdownMode.OnExplicitShutdown);
    }

    public sealed class App : Application
    {
        // The project's page, for Repository and Report a bug (AppMenu.RepositoryUrl).
        public const string RepositoryUrl = "https://github.com/exorev07/AgentLine";

        private readonly SessionWindows _windows = SessionWindows.Default();
        private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(100) };
        private IDisposable? _instance;
        private FileSystemWatcher? _watcher;
        private Notifier? _notifier;
        private TrayIcon? _tray;
        private FlyoutWindow? _flyout;
        private SettingsWindow? _settings;
        private List<SessionState> _all = new();
        private List<SessionState> _ordered = new();
        private string _trayIconFile = "";

        public override void Initialize()
        {
            // The controls' accent (switches, focus) in AgentLine's own lavender, each palette's.
            var fluent = new FluentTheme();
            fluent.Palettes[Avalonia.Styling.ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse(Palette.For(true).Hex("AccentBrush")) };
            fluent.Palettes[Avalonia.Styling.ThemeVariant.Light] = new ColorPaletteResources { Accent = Color.Parse(Palette.For(false).Hex("AccentBrush")) };
            Styles.Add(fluent);
            Name = "AgentLine";
        }

        public override void OnFrameworkInitializationCompleted()
        {
            _instance = Instance.Listen(command => Dispatcher.UIThread.Post(() => OnCommand(command)));
            _notifier = new Notifier(_windows, id => Dispatcher.UIThread.Post(() => FocusSession(id)));
            _tick.Tick += (_, _) => Refresh();
            _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
            _tick.Start();
            Settings.Changed += Refresh;
            Refresh();
            if (_openSettings)
                OpenSettings();
            base.OnFrameworkInitializationCompleted();
        }

        private void OnCommand(string command)
        {
            switch (command)
            {
                case "flyout": ToggleFlyout(); break;
                case "settings": OpenSettings(); break;
                case "quit": Exit(); break;
            }
        }

        // ---- the sessions

        private bool _exiting;

        private void Refresh()
        {
            if (_exiting)
                return;   // no new widget answer for the launcher once quitting
            EnsureWatcher();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            _all = Sessions.Load(clearDead: true);
            _ordered = Sessions.Ordered(_all, now);
            _notifier?.Update(_all, now);
            UpdateTray();
            _flyout?.Update(_ordered, now);
            Genmon.WriteCache(Genmon.Output(now, Palette.Current, Genmon.PanelSize(), _ordered, tooltip: _flyout == null) + "\n");
        }

        // A watcher makes changes show at once; the tick catches anything it misses.
        private void EnsureWatcher()
        {
            if (_watcher != null || !Directory.Exists(SessionState.FolderPath))
                return;
            try
            {
                var w = new FileSystemWatcher(SessionState.FolderPath, "*.json")
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                };
                FileSystemEventHandler changed = (_, _) => Dispatcher.UIThread.Post(() => { _debounce.Stop(); _debounce.Start(); });
                w.Created += changed;
                w.Changed += changed;
                w.Deleted += changed;
                w.Renamed += (_, _) => Dispatcher.UIThread.Post(() => { _debounce.Stop(); _debounce.Start(); });
                w.Error += (_, _) => Dispatcher.UIThread.Post(() => { _watcher?.Dispose(); _watcher = null; });
                w.EnableRaisingEvents = true;
                _watcher = w;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                // Can't watch now; the next tick tries again.
            }
        }

        private void FocusSession(string sessionId)
        {
            SessionState? s = _all.FirstOrDefault(x => string.Equals(x.SessionId, sessionId, StringComparison.OrdinalIgnoreCase));
            if (s != null)
                _windows.Focus(s);
        }

        // ---- the menu (AppMenu's items), for the tray icon and the hover panel

        private sealed record MenuEntry(string Text, Action? OnClick, Func<bool>? Checked = null, bool Enabled = true);

        // The items, in AppMenu's order. Null is a separator.
        private List<MenuEntry?> MenuEntries() => new()
        {
            new MenuEntry($"AgentLine {ErrorLog.Version}", null, Enabled: false),
            null,
            new MenuEntry("Show the widget", () => { Settings.Current.ShowWidget = !Settings.Current.ShowWidget; Settings.Save(); },
                () => Settings.Current.ShowWidget),
            new MenuEntry("Start at login", () => { Autostart.Set(!Autostart.IsOn); RefreshMenu(); }, () => Autostart.IsOn),
            null,
            new MenuEntry("Settings", OpenSettings),
            new MenuEntry("Repository", () => Open(RepositoryUrl)),
            new MenuEntry("Report a bug", () => Open(BugReportUrl())),
            new MenuEntry("View logs", ViewLogs),
            null,
            new MenuEntry("Exit AgentLine", Exit),
        };

        /// <summary>The menu as a right-click menu, for the hover panel (built when it opens).</summary>
        public ContextMenu ContextMenu()
        {
            var menu = new ContextMenu();
            foreach (MenuEntry? entry in MenuEntries())
            {
                if (entry == null)
                {
                    menu.Items.Add(new Separator());
                    continue;
                }
                var item = new MenuItem { Header = entry.Text, IsEnabled = entry.Enabled };
                if (entry.Checked != null)
                {
                    item.ToggleType = MenuItemToggleType.CheckBox;
                    item.IsChecked = entry.Checked();
                }
                if (entry.OnClick is Action onClick)
                    item.Click += (_, _) => onClick();
                menu.Items.Add(item);
            }
            return menu;
        }

        // ---- the tray icon (only when the setting is on)

        private void UpdateTray()
        {
            bool wanted = Settings.Current.ShowTrayIcon;
            if (!wanted)
            {
                if (_tray != null)
                {
                    _tray.IsVisible = false;
                    TrayIcon.SetIcons(this, new TrayIcons());
                    _tray.Dispose();
                    _tray = null;
                    _trayIconFile = "";
                }
                return;
            }
            if (_tray == null)
            {
                var menu = new NativeMenu();
                _menuChecks.Clear();
                foreach (MenuEntry? entry in MenuEntries())
                {
                    if (entry == null)
                    {
                        menu.Items.Add(new NativeMenuItemSeparator());
                        continue;
                    }
                    var item = new NativeMenuItem(entry.Text) { IsEnabled = entry.Enabled };
                    if (entry.Checked != null)
                    {
                        item.ToggleType = MenuItemToggleType.CheckBox;
                        _menuChecks.Add((item, entry.Checked));
                    }
                    if (entry.OnClick is Action onClick)
                        item.Click += (_, _) => onClick();
                    menu.Items.Add(item);
                }
                // The tooltip stays "AgentLine", as on Windows (XFCE's tray also keeps each
                // tooltip it sees as the item's name, in the panel's settings).
                _tray = new TrayIcon { Menu = menu, ToolTipText = "AgentLine" };
                _tray.Clicked += (_, _) => OnTrayClick();
                TrayIcon.SetIcons(this, new TrayIcons { _tray });
            }
            RefreshMenu();
            // AgentLine's own icon, for a dark or a light panel (Assets/Icons, as on Windows).
            string file = Palette.Current.IsDark ? "TrayDark.ico" : "TrayLight.ico";
            if (file != _trayIconFile)
            {
                _trayIconFile = file;
                using Stream icon = typeof(App).Assembly.GetManifestResourceStream("AgentLine.Icons." + file)!;
                _tray.Icon = new WindowIcon(icon);
            }
        }

        private readonly List<(NativeMenuItem Item, Func<bool> Checked)> _menuChecks = new();

        public void RefreshMenu()
        {
            foreach ((NativeMenuItem item, Func<bool> isChecked) in _menuChecks)
                item.IsChecked = isChecked();
        }

        // A left click on the tray icon, as the TrayClick setting says (on Windows too).
        private void OnTrayClick()
        {
            if (Settings.Current.TrayClick == TrayClickAction.ShowHideWidget)
            {
                Settings.Current.ShowWidget = !Settings.Current.ShowWidget;
                Settings.Save();
            }
            else
            {
                OpenSettings();
            }
        }

        // ---- windows

        private void ToggleFlyout()
        {
            if (_flyout != null)
            {
                _flyout.Close();
                return;
            }
            if (_ordered.Count == 0)
                return;
            var flyout = new FlyoutWindow(s => _windows.Focus(s), ContextMenu);
            flyout.Closed += (_, _) =>
            {
                if (_flyout != flyout) return;
                _flyout = null;
                Refresh();   // the widget's tooltip back
            };
            _flyout = flyout;
            Refresh();       // no tooltip over the panel
            flyout.Update(_ordered, DateTimeOffset.UtcNow);
            flyout.ShowNear(X11Windows.Pointer(), X11Windows.DockUnderPointer());
        }

        public void OpenSettings()
        {
            if (_settings != null)
            {
                _settings.Activate();
                return;
            }
            _settings = new SettingsWindow(this);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }

        // The error log in the user's program for text files; with nothing logged, a
        // notification says so, and clicking it opens AgentLine's folder (AppMenu.ViewLogsFromMenu).
        public void ViewLogs()
        {
            if (ErrorLog.HasEntries)
            {
                Open(ErrorLog.Path);
                return;
            }
            Directory.CreateDirectory(ErrorLog.Folder);
            _ = ShowNoErrors();

            async Task ShowNoErrors()
            {
                bool shown = _notifier != null && await _notifier.Message("No errors logged",
                    "AgentLine hasn't run into any problems. Click to open its folder.", () => Open(ErrorLog.Folder));
                if (!shown)
                    Open(ErrorLog.Folder);
            }
        }

        // The bug form with the versions filled in (AppMenu.BugReportUrl); the form's system
        // field is named for Windows, and gets the Linux distribution and desktop here.
        private static string BugReportUrl() =>
            RepositoryUrl + "/issues/new?template=bug_report.yml"
            + "&agentline-version=" + Uri.EscapeDataString(ErrorLog.Version)
            + "&windows-version=" + Uri.EscapeDataString(SystemDescription());

        private static string SystemDescription()
        {
            string distro = "Linux";
            try
            {
                foreach (string line in File.ReadLines("/etc/os-release"))
                    if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
                        distro = line[12..].Trim('"');
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            string desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
            string session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "";
            return $"{distro} ({string.Join(", ", new[] { desktop, session }.Where(x => x.Length > 0))})";
        }

        /// <summary>Opens a file, folder or web page the way the desktop does (xdg-open).</summary>
        public static void Open(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { target }, UseShellExecute = false });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
            {
                ErrorLog.Write("Opening " + target, ex);
            }
        }

        private void Exit()
        {
            _exiting = true;
            _tick.Stop();
            _debounce.Stop();
            // The widget goes at once, not when this answer is too old. Before the socket closes:
            // a second start waits for that, then writes its own answer.
            Genmon.WriteCache(Genmon.Nothing + "\n");
            _instance?.Dispose();
            _watcher?.Dispose();
            _notifier?.Dispose();
            _tray?.Dispose();
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
        }
    }
}
