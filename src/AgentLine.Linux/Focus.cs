using System.Runtime.InteropServices;

namespace AgentLine;

/// <summary>A top-level window: its id, the process that owns it, its title.</summary>
public sealed record WindowInfo(ulong Id, int Pid, string Title);

/// <summary>
/// The desktop's windows, for finding and raising a session's window. X11 (X11Windows) now;
/// a Wayland compositor or a terminal's own tabs (tmux, kitty, wezterm) can be added as other
/// implementations later. The rest of the app only uses SessionWindows.
/// </summary>
public interface IWindowSystem
{
    /// <summary>Top-level windows, bottom of the stack first; empty when it can't tell.</summary>
    IReadOnlyList<WindowInfo> Windows();
    /// <summary>The window in front, or 0.</summary>
    ulong ActiveWindow();
    /// <summary>Brings the window to the front: its desktop, restored if minimised, focused.</summary>
    bool Activate(ulong window);
}

/// <summary>
/// Finds a session's window: from the agent's process up through its parents (/proc) to the
/// first one that owns a window, which is the terminal or VS Code the session runs in. A
/// terminal with several windows (one process for all, as xfce4-terminal) gives the one whose
/// title names the session's project, else the one nearest the front.
/// </summary>
public sealed class SessionWindows
{
    private readonly IWindowSystem _windows;
    private readonly HashSet<int> _loggedMissing = new();

    public SessionWindows(IWindowSystem windows) => _windows = windows;

    /// <summary>
    /// X11 when there is a display, else nothing. AGENTLINE_FAKE_WINDOWS (tests only)
    /// replaces the window list: "id:pid:title;..." bottom first, the last one in front unless
    /// AGENTLINE_FAKE_ACTIVE names another id.
    /// </summary>
    public static SessionWindows Default()
    {
        if (Environment.GetEnvironmentVariable("AGENTLINE_FAKE_WINDOWS") is { } fake)
            return new SessionWindows(new FakeWindows(fake, Environment.GetEnvironmentVariable("AGENTLINE_FAKE_ACTIVE")));
        return new SessionWindows(new X11Windows());
    }

    public WindowInfo? Find(int agentPid, string project = "")
    {
        IReadOnlyList<WindowInfo> all = _windows.Windows();
        if (all.Count == 0)
            return null;
        var byPid = all.GroupBy(w => w.Pid).ToDictionary(g => g.Key, g => g.ToList());
        int pid = agentPid;
        long started = StartTicks(pid);
        for (int depth = 0; depth < 40 && pid > 1; depth++)
        {
            if (byPid.TryGetValue(pid, out List<WindowInfo>? owned))
            {
                if (owned.Count == 1 || project.Length == 0)
                    return owned[^1];
                return owned.LastOrDefault(w => w.Title.Contains(project, StringComparison.OrdinalIgnoreCase)) ?? owned[^1];
            }
            int parent = ParentOf(pid);
            // Linux reuses process ids too: a "parent" that started after its child is really an
            // unrelated process that got the id of a parent that has gone (as on Windows).
            long parentStarted = StartTicks(parent);
            if (parent <= 1 || parentStarted < 0 || started < 0 || parentStarted > started)
                break;
            pid = parent;
            started = parentStarted;
        }
        return null;
    }

    // A process's start (field 22 of /proc/<pid>/stat, clock ticks after boot); -1 if gone.
    private static long StartTicks(int pid)
    {
        try
        {
            string stat = File.ReadAllText($"/proc/{pid}/stat");
            string[] fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > 19 && long.TryParse(fields[19], out long ticks) ? ticks : -1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return -1;
        }
    }

    /// <summary>Brings the session's window to the front. If there is none, logs that once.</summary>
    public bool Focus(SessionState s)
    {
        if (s.AgentPid is not int pid)
            return false;
        WindowInfo? w = Find(pid, s.Project);
        if (w == null)
        {
            if (_loggedMissing.Add(pid))
                ErrorLog.Write("Bringing a session to the front", null,
                    $"No window found for {s.AgentName}'s process {pid} or any process above it.");
            return false;
        }
        return _windows.Activate(w.Id);
    }

    /// <summary>True if the session's window is the one in front (the user is looking at it).</summary>
    public bool IsInFront(SessionState s)
    {
        if (s.AgentPid is not int pid)
            return false;
        ulong active = _windows.ActiveWindow();
        return active != 0 && Find(pid, s.Project)?.Id == active;
    }

    public bool Activate(ulong window) => _windows.Activate(window);

    // Field 4 of /proc/<pid>/stat, counted after the name's closing bracket; 0 if gone.
    public static int ParentOf(int pid)
    {
        try
        {
            string stat = File.ReadAllText($"/proc/{pid}/stat");
            string[] fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > 1 && int.TryParse(fields[1], out int parent) ? parent : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}

/// <summary>A made-up window list, for tests (see SessionWindows.Default).</summary>
public sealed class FakeWindows : IWindowSystem
{
    private readonly List<WindowInfo> _windows = new();
    private readonly ulong _active;
    public List<ulong> Activated { get; } = new();

    public FakeWindows(string spec, string? active)
    {
        foreach (string part in spec.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] f = part.Split(':', 3);
            if (f.Length >= 2 && ulong.TryParse(f[0].Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, null, out ulong id)
                && int.TryParse(f[1], out int pid))
                _windows.Add(new WindowInfo(id, pid, f.Length > 2 ? f[2] : ""));
        }
        _active = active != null && ulong.TryParse(active.Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, null, out ulong a)
            ? a : _windows.LastOrDefault()?.Id ?? 0;
    }

    public IReadOnlyList<WindowInfo> Windows() => _windows;
    public ulong ActiveWindow() => _active;
    public bool Activate(ulong window)
    {
        Activated.Add(window);
        return _windows.Any(w => w.Id == window);
    }
}

/// <summary>
/// X11 through libX11 directly (no xdotool): the window manager's list of windows
/// (_NET_CLIENT_LIST_STACKING, else _NET_CLIENT_LIST), each one's owner (_NET_WM_PID) and title
/// (_NET_WM_NAME), the one in front (_NET_ACTIVE_WINDOW), and raising one the way a pager or
/// taskbar does (EWMH: switch to its desktop, then ask for it to be activated, source 2), which
/// also restores a minimised window. Only windows Alt+Tab would show are listed, as on Windows
/// (TerminalWindow.TopLevelWindows): not a dialog of another window (WM_TRANSIENT_FOR) and not
/// kept off the task list (_NET_WM_STATE_SKIP_TASKBAR). VS Code's "Trust this folder" dialog, say,
/// belongs to its folder window and must never be the one brought up.
/// </summary>
public sealed class X11Windows : IWindowSystem
{
    public IReadOnlyList<WindowInfo> Windows()
    {
        var list = new List<WindowInfo>();
        WithDisplay(display =>
        {
            ulong root = XDefaultRootWindow(display);
            ulong[] ids = Cardinals(display, root, Atom(display, "_NET_CLIENT_LIST_STACKING"), XA_WINDOW);
            if (ids.Length == 0)
                ids = Cardinals(display, root, Atom(display, "_NET_CLIENT_LIST"), XA_WINDOW);
            ulong pidAtom = Atom(display, "_NET_WM_PID");
            ulong nameAtom = Atom(display, "_NET_WM_NAME");
            ulong utf8 = Atom(display, "UTF8_STRING");
            ulong transientAtom = Atom(display, "WM_TRANSIENT_FOR");
            ulong stateAtom = Atom(display, "_NET_WM_STATE");
            ulong skipTaskbar = Atom(display, "_NET_WM_STATE_SKIP_TASKBAR");
            const ulong XA_ATOM = 4;
            foreach (ulong id in ids)
            {
                if (Cardinals(display, id, transientAtom, XA_WINDOW).Length > 0
                    || Cardinals(display, id, stateAtom, XA_ATOM).Contains(skipTaskbar))
                    continue;
                ulong[] pid = Cardinals(display, id, pidAtom, XA_CARDINAL);
                if (pid.Length > 0)
                    list.Add(new WindowInfo(id, (int)pid[0], Text(display, id, nameAtom, utf8)));
            }
        });
        return list;
    }

    public ulong ActiveWindow()
    {
        ulong active = 0;
        WithDisplay(display =>
        {
            ulong[] a = Cardinals(display, XDefaultRootWindow(display), Atom(display, "_NET_ACTIVE_WINDOW"), XA_WINDOW);
            active = a.Length > 0 ? a[0] : 0;
        });
        return active;
    }

    public bool Activate(ulong window)
    {
        bool sent = false;
        WithDisplay(display =>
        {
            ulong root = XDefaultRootWindow(display);
            // The request carries the X server's current time: with 0 ("now") xfwm4 refuses it
            // while another window has had input more recently (seen: our own hover panel).
            long time = (long)ServerTime(display, root);
            // Its desktop first, if it's on another one (0xFFFFFFFF: on all of them).
            ulong[] desktop = Cardinals(display, window, Atom(display, "_NET_WM_DESKTOP"), XA_CARDINAL);
            ulong[] current = Cardinals(display, root, Atom(display, "_NET_CURRENT_DESKTOP"), XA_CARDINAL);
            if (desktop.Length > 0 && current.Length > 0 && desktop[0] != current[0] && desktop[0] != 0xFFFFFFFF)
                Send(display, root, root, Atom(display, "_NET_CURRENT_DESKTOP"), (long)desktop[0], time, 0);
            // Source 2: a pager or taskbar asking on the user's behalf, which window managers
            // honour (an application's own request may be refused as focus stealing).
            Send(display, root, window, Atom(display, "_NET_ACTIVE_WINDOW"), 2, time, 0);
            XFlush(display);
            sent = true;
        });
        return sent;
    }

    /// <summary>Where the pointer is, in screen pixels; null without X.</summary>
    public static (int X, int Y)? Pointer()
    {
        (int, int)? at = null;
        WithDisplay(display =>
        {
            ulong root = XDefaultRootWindow(display);
            if (XQueryPointer(display, root, out _, out _, out int x, out int y, out _, out _, out _))
                at = (x, y);
        });
        return at;
    }

    /// <summary>
    /// The panel (or bar) under the pointer, in screen pixels: the window there that calls itself
    /// a dock (_NET_WM_WINDOW_TYPE_DOCK, as the XFCE panel and Polybar do). Null when there is
    /// none, or without X.
    /// </summary>
    public static PanelRect? DockUnderPointer()
    {
        PanelRect? found = null;
        WithDisplay(display =>
        {
            ulong root = XDefaultRootWindow(display);
            ulong typeAtom = Atom(display, "_NET_WM_WINDOW_TYPE");
            ulong dock = Atom(display, "_NET_WM_WINDOW_TYPE_DOCK");
            const ulong XA_ATOM = 4;
            // XQueryPointer on a window names its child under the pointer. A window manager
            // may wrap a window in a frame of its own, so look a few levels down, not only at
            // the top-level window.
            ulong window = root;
            for (int depth = 0; depth < 3; depth++)
            {
                if (!XQueryPointer(display, window, out _, out ulong child, out _, out _, out _, out _, out _)
                    || child == 0)
                    return;
                window = child;
                if (!Cardinals(display, window, typeAtom, XA_ATOM).Contains(dock))
                    continue;
                // Width and height from the window itself, its place on the screen by
                // translating its top-left corner to the root window's coordinates.
                if (XGetGeometry(display, window, out _, out _, out _, out uint width, out uint height, out _, out _) != 0
                    && XTranslateCoordinates(display, window, root, 0, 0, out int x, out int y, out _))
                    found = new PanelRect(x, y, (int)width, (int)height);
                return;
            }
        });
        return found;
    }

    // The X server's time now: append nothing to a property of the root window and read the
    // time on the change it reports (the usual way to get it without a user event).
    private static ulong ServerTime(IntPtr display, ulong root)
    {
        XSelectInput(display, root, PropertyChangeMask);
        XChangeProperty(display, root, Atom(display, "_AGENTLINE_TIME"), XA_STRING, 8, PropModeAppend, IntPtr.Zero, 0);
        IntPtr ev = Marshal.AllocHGlobal(192);
        try
        {
            XWindowEvent(display, root, PropertyChangeMask, ev);
            return (ulong)Marshal.ReadInt64(ev, 48);   // XPropertyEvent.time on 64-bit
        }
        finally
        {
            Marshal.FreeHGlobal(ev);
            XSelectInput(display, root, 0);
        }
    }

    private static void Send(IntPtr display, ulong root, ulong window, ulong type, long l0, long l1, long l2)
    {
        var e = new XClientMessageEvent
        {
            type = ClientMessage,
            send_event = 1,
            display = display,
            window = window,
            message_type = type,
            format = 32,
            l0 = l0,
            l1 = l1,
            l2 = l2,
        };
        XSendEvent(display, root, false, SubstructureRedirectMask | SubstructureNotifyMask, ref e);
    }

    // ---- libX11 ----

    private static readonly object Lock = new();
    // A window can vanish between listing it and asking about it; libX11's default error
    // handler would then end the whole program. This one ignores errors (the query just fails).
    private static readonly XErrorHandler IgnoreErrors = (_, _) => 0;
    private static bool _handlerSet;

    private static void WithDisplay(Action<IntPtr> action)
    {
        if (Environment.GetEnvironmentVariable("DISPLAY") is not { Length: > 0 })
            return;
        lock (Lock)
        {
            try
            {
                if (!_handlerSet)
                {
                    XSetErrorHandler(IgnoreErrors);
                    _handlerSet = true;
                }
                IntPtr display = XOpenDisplay(IntPtr.Zero);
                if (display == IntPtr.Zero)
                    return;
                try { action(display); }
                finally { XCloseDisplay(display); }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                // No libX11 (a Wayland-only system): no windows to find.
            }
        }
    }

    private static ulong Atom(IntPtr display, string name) => XInternAtom(display, name, false);

    // A property of format 32 (window ids, numbers): libX11 hands them back as C longs.
    private static ulong[] Cardinals(IntPtr display, ulong window, ulong property, ulong type)
    {
        if (XGetWindowProperty(display, window, property, 0, 4096, false, type, out _, out int format,
                out ulong count, out _, out IntPtr data) != 0 || data == IntPtr.Zero)
            return Array.Empty<ulong>();
        try
        {
            if (format != 32) return Array.Empty<ulong>();
            var values = new ulong[count];
            for (int i = 0; i < (int)count; i++)
                values[i] = (ulong)Marshal.ReadInt64(data, i * 8);
            return values;
        }
        finally
        {
            XFree(data);
        }
    }

    private static string Text(IntPtr display, ulong window, ulong property, ulong type)
    {
        if (XGetWindowProperty(display, window, property, 0, 1024, false, type, out _, out int format,
                out ulong count, out _, out IntPtr data) != 0 || data == IntPtr.Zero)
            return "";
        try
        {
            return format == 8 ? Marshal.PtrToStringUTF8(data, (int)count) ?? "" : "";
        }
        finally
        {
            XFree(data);
        }
    }

    private const int ClientMessage = 33;
    private const ulong XA_CARDINAL = 6;
    private const ulong XA_WINDOW = 33;
    private const ulong XA_STRING = 31;
    private const long PropertyChangeMask = 1L << 22;
    private const int PropModeAppend = 2;
    private const long SubstructureNotifyMask = 1L << 19;
    private const long SubstructureRedirectMask = 1L << 20;

    // XClientMessageEvent, padded to the size of an XEvent (24 longs), as XSendEvent reads that much.
    [StructLayout(LayoutKind.Sequential, Size = 192)]
    private struct XClientMessageEvent
    {
        public int type;
        public ulong serial;
        public int send_event;
        public IntPtr display;
        public ulong window;
        public ulong message_type;
        public int format;
        public long l0, l1, l2, l3, l4;
    }

    private delegate int XErrorHandler(IntPtr display, IntPtr error);

    private const string LibX11 = "libX11.so.6";

    [DllImport(LibX11)] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(LibX11)] private static extern int XCloseDisplay(IntPtr display);
    [DllImport(LibX11)] private static extern ulong XDefaultRootWindow(IntPtr display);
    [DllImport(LibX11)] private static extern ulong XInternAtom(IntPtr display, string name, bool onlyIfExists);
    [DllImport(LibX11)] private static extern int XFree(IntPtr data);
    [DllImport(LibX11)] private static extern int XFlush(IntPtr display);
    [DllImport(LibX11)] private static extern IntPtr XSetErrorHandler(XErrorHandler handler);
    [DllImport(LibX11)]
    private static extern int XGetWindowProperty(IntPtr display, ulong window, ulong property, long offset, long length,
        bool delete, ulong type, out ulong actualType, out int actualFormat, out ulong count, out ulong bytesAfter, out IntPtr data);
    [DllImport(LibX11)]
    private static extern int XSendEvent(IntPtr display, ulong window, bool propagate, long mask, ref XClientMessageEvent e);
    [DllImport(LibX11)] private static extern int XSelectInput(IntPtr display, ulong window, long mask);
    [DllImport(LibX11)]
    private static extern int XChangeProperty(IntPtr display, ulong window, ulong property, ulong type, int format, int mode, IntPtr data, int count);
    [DllImport(LibX11)] private static extern int XWindowEvent(IntPtr display, ulong window, long mask, IntPtr ev);
    [DllImport(LibX11)]
    private static extern bool XQueryPointer(IntPtr display, ulong window, out ulong root, out ulong child,
        out int rootX, out int rootY, out int winX, out int winY, out uint mask);
    [DllImport(LibX11)]
    private static extern int XGetGeometry(IntPtr display, ulong drawable, out ulong root, out int x, out int y,
        out uint width, out uint height, out uint border, out uint depth);
    [DllImport(LibX11)]
    private static extern bool XTranslateCoordinates(IntPtr display, ulong from, ulong to, int x, int y,
        out int toX, out int toY, out ulong child);
}

/// <summary>A panel's place on the screen, in pixels.</summary>
public readonly record struct PanelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}
