using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace AgentLine;

/// <summary>
/// The app's menu, the same whether it's opened by right-clicking the box or the tray icon.
/// Each of the two gets its own copy (a WPF menu can only belong to one place at a time);
/// what the items do lives in App, so the copies can't drift apart.
/// Its look (colours, rounded corners, where the icon and tick go) is in Themes/Menu.xaml.
/// </summary>
public sealed class AppMenu
{
    // The project's page, for "Repository" and "Report a bug", and where the update check
    // looks (UpdateCheck.cs). Empty hides both items and turns the check off (e.g. for a fork
    // without its own page).
    internal static readonly string RepositoryUrl = "https://github.com/exorev07/AgentLine";

    // Icons are characters of Segoe Fluent Icons, the icon font Windows 11 itself uses
    // (Themes/Menu.xaml picks the font). Codes: Microsoft's "Segoe Fluent Icons font" page.
    private const string SettingsIcon = "\uE713";  // a gear
    private const string ViewIcon = "";        // an eye
    private const string PowerIcon = "";       // a power button
    private const string CodeIcon = "";        // </>
    private const string BugIcon = "";         // a bug
    private const string DocumentIcon = "";    // a page
    private const string SignOutIcon = "";     // an arrow leaving a box

    private readonly MenuItem _showBox;
    private readonly MenuItem _startAtLogin;

    public ContextMenu Menu { get; } = new();

    public AppMenu()
    {
        var app = (App)Application.Current;

        // The title: name and version (something to quote in a bug report), centred in
        // the accent colour. Disabled so it can't be clicked or picked; look in Themes/Menu.xaml.
        var title = new MenuItem { Header = $"AgentLine {ErrorLog.Version}", IsEnabled = false };
        title.SetResourceReference(FrameworkElement.StyleProperty, "MenuTitle");
        Menu.Items.Add(title);
        Menu.Items.Add(new Separator());

        // Checkable items show a tick on the right while on. Refresh sets the ticks before the
        // menu opens.
        _showBox = Add("Show the widget", ViewIcon, item => app.SetBoxShown(item.IsChecked));
        _showBox.IsCheckable = true;
        _startAtLogin = Add("Start at login", PowerIcon, item => StartAtLogin.Set(item.IsChecked));
        _startAtLogin.IsCheckable = true;
        Menu.Items.Add(new Separator());

        Add("Settings", SettingsIcon, _ => app.OpenSettings());
        if (RepositoryUrl != "")
        {
            Add("Repository", CodeIcon, _ => OpenInShell(RepositoryUrl));
            Add("Report a bug", BugIcon, _ => OpenInShell(BugReportUrl()));
        }
        Add("View logs", DocumentIcon, _ => ViewLogsFromMenu());
        Menu.Items.Add(new Separator());

        Add("Exit AgentLine", SignOutIcon, _ => app.ExitApp());
    }

    /// <summary>Brings the ticks and colours up to date. Call just before opening.</summary>
    public void Refresh()
    {
        // The menu isn't part of any window, and WPF passes a change of the app's resources
        // (Theme swapping light/dark or see-through colours) only to windows, so the menu would
        // keep the colours it was first shown with. It carries the current palette in its own
        // resources instead: replacing that dictionary makes WPF update every colour in it.
        var merged = Menu.Resources.MergedDictionaries;
        if (Theme.Palette != null && (merged.Count == 0 || merged[0] != Theme.Palette))
        {
            merged.Clear();
            merged.Add(Theme.Palette);
        }

        _showBox.IsChecked = ((App)Application.Current).BoxShown;
        _startAtLogin.IsChecked = StartAtLogin.IsOn;
    }

    // Adds a row; onClick gets the row itself (a checkable row's tick has flipped by then).
    private MenuItem Add(string text, string icon, Action<MenuItem> onClick)
    {
        var item = new MenuItem { Header = text, Icon = icon };
        item.Click += (_, _) => onClick(item);
        Menu.Items.Add(item);
        return item;
    }

    // The error log, in the program Windows uses for .log files (Notepad unless changed).
    // Returns false, opening nothing, while nothing has been logged.
    internal static bool ViewLogs()
    {
        if (!ErrorLog.HasEntries)
            return false;
        OpenInShell(ErrorLog.Path);
        return true;
    }

    // From the menu there is no window to say "nothing logged" in, so a notification says it.
    // Clicking it opens the AgentLine folder. If it can't be shown, the folder opens at once.
    private static void ViewLogsFromMenu()
    {
        if (ViewLogs())
            return;
        if (!((App)Application.Current).Notify("No errors logged",
                "AgentLine hasn't run into any problems. Click to open its folder.",
                () => OpenInShell(ErrorLog.Folder)))
            OpenInShell(ErrorLog.Folder);
    }

    /// <summary>
    /// The repository's bug report form, with the AgentLine and Windows versions filled in
    /// (GitHub fills a form's fields from query parameters named by the fields' ids in
    /// .github/ISSUE_TEMPLATE/bug_report.yml). Nothing is sent: it only opens in the browser,
    /// where the user sees and can change everything before submitting.
    /// </summary>
    internal static string BugReportUrl() =>
        RepositoryUrl + "/issues/new?template=bug_report.yml"
        + "&agentline-version=" + Uri.EscapeDataString(ErrorLog.Version)
        + "&windows-version=" + Uri.EscapeDataString(WindowsVersion());

    // E.g. "Windows 11 24H2 (build 26100.2605)", like the form's example. The registry's
    // ProductName still says "Windows 10" on Windows 11, so the name comes from the build
    // number instead (Windows 11 starts at build 22000).
    private static string WindowsVersion()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string build = key?.GetValue("CurrentBuild") as string ?? "";
            string release = key?.GetValue("DisplayVersion") as string ?? "";
            string name = int.TryParse(build, out int b) && b >= 22000 ? "Windows 11" : "Windows 10";
            string full = key?.GetValue("UBR") is int ubr ? $"{build}.{ubr}" : build;
            return build.Length == 0 ? "" : $"{name} {release} (build {full})".Replace("  ", " ");
        }
        catch (Exception)
        {
            return "";   // left for the user to fill in
        }
    }

    // Opens a file, folder or web page the way double-clicking it would (the browser for a link).
    internal static void OpenInShell(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.FileNotFoundException)
        {
            // Deleted since the menu opened, or nothing set up to open it: nothing to do.
        }
    }
}
