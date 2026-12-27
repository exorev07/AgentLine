using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace AgentLine;

/// <summary>
/// Finds the window a session's agent (Claude Code, Codex, Antigravity) runs in (a terminal or VS Code) and
/// brings it to the front, in Windows Terminal also switches to the session's tab, in herdr to its pane
/// (`Herdr.cs`) and in Orca to its terminal (`Orca.cs`). Only asks Windows (and herdr or Orca) about
/// processes, windows and their titles;
/// reads nothing from inside them.
/// </summary>
public static class TerminalWindow
{
    // How far up the parent processes to look for a window. Claude Code -> shell -> terminal
    // is the usual chain; VS Code adds a few helper processes in between.
    private const int MaxDepth = 8;

    /// <summary>
    /// Brings the session's window to the front, restoring it if minimized. Returns false if
    /// no window was found or Windows refused. Windows only lets an app take the foreground
    /// right after the user has interacted with it, so call this from a click.
    /// </summary>
    public static bool Focus(SessionState session)
    {
        DoneSeen.MarkSeen(session);   // brought up: its finished turn is no longer new (green)
        IntPtr hwnd = Find(session, out string? tabTitle, out Herdr.Server? herdr, out bool unsure);

        // herdr: switch it to the session's pane, even if its window wasn't found (it may be
        // in front already). That runs herdr a few times, so off the UI thread.
        if (herdr != null && session.AgentPid is int pid)
        {
            if (unsure)
            {
                // Several herdr sessions have windows open and which one shows this session
                // isn't known yet: switching the pane finds that out from herdr, so bring up the
                // window after it. Windows still lets us: the click was the last input.
                Task.Run(() =>
                {
                    Herdr.FocusPane(herdr, pid, ProcessList());
                    IntPtr window = Find(session, out string? title, out _, out _);
                    if (window != IntPtr.Zero)
                        BringUp(window, title);
                });
                return true;
            }
            Task.Run(() => Herdr.FocusPane(herdr, pid, ProcessList()));
        }

        // Orca: switch it to the session's terminal tab as well, found by the console's title
        // (Orca.cs). That runs Orca's command line twice (~300 ms each), so off the UI thread.
        if (herdr == null && session.AgentPid is int orcaPid && OrcaCli(orcaPid) is string cli)
        {
            ReadConsole(orcaPid, out string title);
            if (title.Length > 0)
                Task.Run(() => Orca.ShowTerminal(cli, title));
        }

        return hwnd != IntPtr.Zero && BringUp(hwnd, tabTitle);
    }

    // Brings a window to the front, restoring it if minimized, and in Windows Terminal switches
    // to the tab named tabTitle (if given).
    private static bool BringUp(IntPtr hwnd, string? tabTitle)
    {
        if (IsIconic(hwnd))
            ShowWindow(hwnd, SW_RESTORE);
        bool focused = SetForegroundWindow(hwnd);

        // Windows Terminal: the window is in front now; switch to the session's tab as well.
        // UI Automation asks Windows Terminal itself, which could keep us waiting if it's busy,
        // so off the UI thread (the box shares the taskbar's input queue: never wait there).
        if (tabTitle != null)
            Task.Run(() => SelectTab(hwnd, tabTitle));
        return focused;
    }

    /// <summary>
    /// True if the session's window is the one in front (the user is likely looking at it).
    /// In Windows Terminal it must also show the session's tab, found by its title as Focus
    /// does (UI Automation). In herdr it's herdr's window showing the session's tab: one window
    /// holds all of herdr's sessions, so it asks herdr. Both make this slow at times: call it
    /// off the UI thread.
    /// </summary>
    public static bool IsInFront(SessionState session)
    {
        IntPtr front = GetForegroundWindow();
        if (front == IntPtr.Zero)
            return false;
        IntPtr hwnd = Find(session, out string? tabTitle, out Herdr.Server? herdr, out bool unsure);
        // Unsure which herdr window is the session's: asking herdr below tells, so look again then.
        if (!unsure && !SameWindow(front, hwnd))
            return false;
        // herdr: whether it shows the session's tab. If herdr can't tell, count it as in front, as before.
        if (herdr != null && session.AgentPid is int pid)
        {
            bool showing = Herdr.IsShowing(herdr, pid, ProcessList()) ?? true;
            return showing && (!unsure || SameWindow(front, Find(session)));
        }
        // Windows Terminal: whether the session's tab is the one showing. If that can't be told
        // (no single tab has its title), the window in front counts, as before.
        if (tabTitle != null)
            return TabShowing(hwnd, tabTitle) ?? true;
        return true;
    }

    /// <summary>
    /// Whether the tab titled <paramref name="title"/> is the one <paramref name="window"/>
    /// (Windows Terminal) shows: true with a single tab, null if no single tab has that title
    /// or the window changed meanwhile. Matches titles as SelectTab does.
    /// </summary>
    private static bool? TabShowing(IntPtr window, string title)
    {
        try
        {
            AutomationElementCollection tabs = AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            if (tabs.Count < 2)
                return true;   // one tab (or none listed): it's the one showing
            AutomationElement? tab = OnlyMatch(tabs, name => name == title)
                ?? OnlyMatch(tabs, name => WithoutStatusSign(name) == WithoutStatusSign(title));
            if (tab != null && tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object pattern))
                return ((SelectionItemPattern)pattern).Current.IsSelected;
            return null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return null;
        }
    }

    private static bool SameWindow(IntPtr front, IntPtr hwnd) =>
        hwnd != IntPtr.Zero && GetAncestor(front, GA_ROOTOWNER) == GetAncestor(hwnd, GA_ROOTOWNER);

    /// <summary>The session's window, or IntPtr.Zero if it can't be found.</summary>
    public static IntPtr Find(SessionState session) => Find(session, out _, out _, out _);

    // tabTitle: the session's console title when the window is Windows Terminal's (its tab
    // shows that title), else null. herdr: the herdr server the session runs under, else null.
    // unsure: herdr windows of several sessions are open and which one is the session's isn't
    // known yet (Herdr.WindowProcesses).
    private static IntPtr Find(SessionState session, out string? tabTitle, out Herdr.Server? herdr, out bool unsure)
    {
        tabTitle = null;
        herdr = null;
        unsure = false;
        if (session.AgentPid is not int pid || session.IsDead())
            return IntPtr.Zero;

        // In herdr the agent's console and parents belong to herdr's server, which has no
        // window: look for herdr's own window instead (its screen in a terminal, or herdr-app).
        Dictionary<int, (int Parent, string Name)> processes = ProcessList();
        herdr = Herdr.ServerOf(pid, processes);
        if (herdr != null)
            return HerdrWindow(processes, herdr, out tabTitle, out unsure);

        IntPtr fromConsole = FromConsole(pid, out tabTitle);
        if (fromConsole != IntPtr.Zero)
            return fromConsole;
        IntPtr fromParents = FromParents(pid, session.Project, processes);
        if (fromParents != IntPtr.Zero)
            return fromParents;
        return OrcaWindow(pid, processes);
    }

    /// <summary>
    /// Orca's window, for a session in one of Orca's terminals that FromParents can't place.
    /// Orca runs its terminals under a background process (orca-terminal-host.exe) that keeps
    /// running when Orca is closed. Once Orca has been reopened, the session's parents lead
    /// only to the Orca that has gone, and the new Orca window isn't among them. Orca has
    /// one window, so bring that up. IntPtr.Zero if the session isn't in Orca or Orca's window
    /// isn't open.
    /// </summary>
    private static IntPtr OrcaWindow(int pid, Dictionary<int, (int Parent, string Name)> processes) =>
        InOrca(pid, processes) ? OrcaApp(processes, out _) : IntPtr.Zero;

    // True if the process runs in one of Orca's terminals (its parents include Orca's terminal host).
    private static bool InOrca(int pid, Dictionary<int, (int Parent, string Name)> processes)
    {
        for (int depth = 0; depth < MaxDepth && processes.TryGetValue(pid, out var info); depth++)
        {
            if (info.Name.Equals("orca-terminal-host.exe", StringComparison.OrdinalIgnoreCase))
                return true;
            pid = info.Parent;
        }
        return false;
    }

    // Orca's window and its process id, or IntPtr.Zero if Orca isn't open. The background
    // process has its own Orca.exe processes too, but those have no window.
    private static IntPtr OrcaApp(Dictionary<int, (int Parent, string Name)> processes, out int appPid)
    {
        foreach (var (owner, list) in TopLevelWindows())
        {
            if (processes.TryGetValue(owner, out var info) &&
                info.Name.Equals("Orca.exe", StringComparison.OrdinalIgnoreCase))
            {
                appPid = owner;
                return list[0].Item1;   // the window handle (the list holds handle, title)
            }
        }
        appPid = 0;
        return IntPtr.Zero;
    }

    // Orca's command line tool, from the open Orca app's folder, if the process runs in one of
    // Orca's terminals; else null. (Orca's terminal host runs from a copy elsewhere, without it.)
    private static string? OrcaCli(int pid)
    {
        Dictionary<int, (int Parent, string Name)> processes = ProcessList();
        if (!InOrca(pid, processes) || OrcaApp(processes, out int appPid) == IntPtr.Zero)
            return null;
        string? appExe = Herdr.ImagePath(appPid);
        return appExe == null ? null : Orca.CliOf(appExe);
    }

    /// <summary>
    /// herdr's window. herdr-app: the app's window. herdr in a terminal: the window of the first
    /// herdr client whose console shows in one (Windows Terminal, the classic console) or,
    /// failing that, whose parents have one (VS Code's terminal), clients of the session's own
    /// herdr session first.
    /// </summary>
    private static IntPtr HerdrWindow(Dictionary<int, (int Parent, string Name)> processes, Herdr.Server server,
        out string? tabTitle, out bool unsure)
    {
        tabTitle = null;
        List<int> owners = Herdr.WindowProcesses(server, processes, out unsure);
        if (server.Kind == Herdr.Kind.App)
        {
            Dictionary<int, List<(IntPtr Hwnd, string Title)>> windows = TopLevelWindows();
            foreach (int app in owners)
            {
                if (windows.TryGetValue(app, out var list))
                    return list[0].Hwnd;   // front to back
            }
            return IntPtr.Zero;
        }

        foreach (int client in owners)
        {
            IntPtr hwnd = FromConsole(client, out tabTitle);
            if (hwnd != IntPtr.Zero)
                return hwnd;
        }
        foreach (int client in owners)
        {
            IntPtr hwnd = FromParents(client, "", processes);
            if (hwnd != IntPtr.Zero)
                return hwnd;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// The window showing the process's console. In the classic console that's the console
    /// window itself. In Windows Terminal the console is a hidden "pseudo console" window that
    /// Windows Terminal makes owned by its own window, which tells us which terminal window it
    /// is when several are open. Other hosts (VS Code) leave it unowned: then IntPtr.Zero.
    /// For Windows Terminal it also gives the console's title, which is what the session's tab
    /// shows as its name (the agent or shell sets it), to find the tab by.
    /// </summary>
    private static IntPtr FromConsole(int pid, out string? tabTitle)
    {
        tabTitle = null;
        IntPtr console = ReadConsole(pid, out string title);
        if (console == IntPtr.Zero)
            return IntPtr.Zero;

        if (ClassName(console) != "PseudoConsoleWindow")
            return IsWindowVisible(console) ? console : IntPtr.Zero;

        IntPtr owner = GetAncestor(console, GA_ROOTOWNER);
        if (owner == console || !IsWindowVisible(owner))
            return IntPtr.Zero;
        if (title.Length > 0)
            tabTitle = title;
        return owner;
    }

    /// <summary>
    /// The process's console window (IntPtr.Zero if it has none) and the console's title
    /// ("" if none), which the agent or shell sets.
    /// </summary>
    private static readonly object ConsoleLock = new();

    private static IntPtr ReadConsole(int pid, out string title)
    {
        title = "";
        // A process can see only its own console's window, so borrow the session's console for
        // a moment. The app has no console of its own, so FreeConsole loses nothing.
        // Ctrl+C in that terminal must not reach us while attached: ignore it meanwhile.
        IntPtr console = IntPtr.Zero;
        // One at a time: the console is the whole process's, and clicks (UI thread), DoneSeen
        // and notifications (thread pool) can all get here at once. Without the lock one
        // thread's FreeConsole detaches another mid-read, which then finds no window.
        lock (ConsoleLock)
        {
            SetConsoleCtrlHandler(IntPtr.Zero, true);
            try
            {
                FreeConsole();
                if (AttachConsole(pid))
                {
                    console = GetConsoleWindow();
                    var sb = new StringBuilder(1024);
                    if (GetConsoleTitleW(sb, (uint)sb.Capacity) > 0)
                        title = sb.ToString();
                    FreeConsole();
                }
            }
            finally
            {
                SetConsoleCtrlHandler(IntPtr.Zero, false);
            }
        }
        return console;
    }

    /// <summary>
    /// Switches a Windows Terminal window to the tab named <paramref name="title"/>, through
    /// UI Automation (Windows' accessibility interface, which lists the tabs with their names
    /// and can select one, as a screen reader would). Does nothing unless exactly one tab
    /// matches: two tabs with the same name, a profile that fixes the tab's name, or a session
    /// in a split pane that isn't the focused one (the tab shows that pane's title) leave the
    /// window as it is. Runs on a background thread.
    /// </summary>
    private static void SelectTab(IntPtr window, string title)
    {
        try
        {
            AutomationElementCollection tabs = AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            if (tabs.Count < 2)
                return;   // one tab: the window is enough

            // Exact names first. Claude Code starts its title with a status sign that changes
            // as it works (a spinner), so it may have moved on since the title was read: then
            // compare without it.
            AutomationElement? tab = OnlyMatch(tabs, name => name == title)
                ?? OnlyMatch(tabs, name => WithoutStatusSign(name) == WithoutStatusSign(title));
            if (tab != null && tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object pattern))
            {
                var item = (SelectionItemPattern)pattern;
                if (!item.Current.IsSelected)
                    item.Select();
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            // The window closed or changed meanwhile: it's in front, which is the main thing.
        }
    }

    // The one tab whose name passes the test, or null if none or several do.
    private static AutomationElement? OnlyMatch(AutomationElementCollection tabs, Func<string, bool> test)
    {
        AutomationElement? found = null;
        foreach (AutomationElement tab in tabs)
        {
            if (!test(tab.Current.Name))
                continue;
            if (found != null)
                return null;
            found = tab;
        }
        return found;
    }

    // "✳ Fix the tests" -> "Fix the tests": drops a leading word made of signs only (no letter
    // or digit), as Claude Code's spinner. Other titles come back unchanged.
    internal static string WithoutStatusSign(string title)
    {
        int space = title.IndexOf(' ');
        return space > 0 && !title[..space].Any(char.IsLetterOrDigit) ? title[(space + 1)..] : title;
    }

    /// <summary>
    /// Walks up from the agent's process to the first parent that has a normal window.
    /// If it has several (VS Code: one per folder), prefers the one whose title names the
    /// project, else the one nearest the front.
    /// </summary>
    private static IntPtr FromParents(int pid, string project, Dictionary<int, (int Parent, string Name)> processes)
    {
        Dictionary<int, List<(IntPtr Hwnd, string Title)>> windows = TopLevelWindows();

        DateTime? childStarted = StartTime(pid);
        for (int depth = 0; depth < MaxDepth; depth++)
        {
            if (!processes.TryGetValue(pid, out var info))
                break;
            int parent = info.Parent;
            if (parent == 0 || !processes.TryGetValue(parent, out var parentInfo))
                break;

            // Windows reuses process ids: a "parent" that started after its child is really an
            // unrelated process that got the id of the parent that has gone.
            DateTime? parentStarted = StartTime(parent);
            if (parentStarted == null || childStarted == null || parentStarted > childStarted)
                break;
            // Explorer is the parent of anything started from the desktop or Start menu;
            // its windows are folders, never the session's.
            if (parentInfo.Name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
                break;

            if (windows.TryGetValue(parent, out var list))
            {
                foreach (var w in list)
                {
                    if (project.Length > 0 && w.Title.Contains(project, StringComparison.OrdinalIgnoreCase))
                        return w.Hwnd;
                }
                return list[0].Hwnd;   // EnumWindows lists front to back
            }

            pid = parent;
            childStarted = parentStarted;
        }
        return IntPtr.Zero;
    }

    /// <summary>Every process's parent id and exe name, from one snapshot.</summary>
    private static Dictionary<int, (int Parent, string Name)> ProcessList()
    {
        var result = new Dictionary<int, (int, string)>();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == INVALID_HANDLE_VALUE)
            return result;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (bool ok = Process32FirstW(snap, ref entry); ok; ok = Process32NextW(snap, ref entry))
                result[(int)entry.th32ProcessID] = ((int)entry.th32ParentProcessID, entry.szExeFile);
        }
        finally
        {
            CloseHandle(snap);
        }
        return result;
    }

    /// <summary>
    /// The windows Alt+Tab would show (visible, titled, not owned by another window, not a
    /// tool window, not hidden by the system), grouped by process id, front to back.
    /// </summary>
    private static Dictionary<int, List<(IntPtr, string)>> TopLevelWindows()
    {
        var result = new Dictionary<int, List<(IntPtr, string)>>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero)
                return true;
            if ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0)
                return true;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            string title = Title(hwnd);
            if (title.Length == 0)
                return true;

            GetWindowThreadProcessId(hwnd, out uint owner);
            if (!result.TryGetValue((int)owner, out var list))
                result[(int)owner] = list = new List<(IntPtr, string)>();
            list.Add((hwnd, title));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    internal static DateTime? StartTime(int pid)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero)
            return null;
        try
        {
            return GetProcessTimes(handle, out long created, out _, out _, out _)
                ? DateTime.FromFileTimeUtc(created)
                : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static string Title(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string ClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    // ---- Win32 ----

    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint GA_ROOTOWNER = 3;
    private const uint GW_OWNER = 4;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int DWMWA_CLOAKED = 14;
    private const int SW_RESTORE = 9;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit,
        out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetConsoleTitleW(StringBuilder title, uint size);

    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int cmd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}
