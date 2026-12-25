using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AgentLine;

/// <summary>
/// AgentLine's icon in the notification area (the tray). Right-click opens the app menu
/// (AppMenu), the same one the box has; a left-click raises Clicked (App decides what it
/// does). It also sends AgentLine's notifications (Notifier.cs). Windows 11 puts a new tray icon in the ^
/// overflow; the user can drag it onto the taskbar.
/// </summary>
// WPF has no tray icon of its own, so this calls Windows' Shell_NotifyIcon directly. The icon
// needs a window to send its clicks to: a hidden one of its own, as the box (a child of the
// taskbar) can't be used for that.
public sealed class TrayIcon : IDisposable
{
    private const int IconId = 1;
    private const int CallbackMessage = 0x8001;   // WM_APP + 1: "something happened to the icon"
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(2);
    // The menu opens this long after the click, see WndProc.
    private static readonly TimeSpan MenuDelay = TimeSpan.FromMilliseconds(150);

    // Explorer sends this to every top-level window when it (re)creates the taskbar, e.g.
    // after a restart, which wipes all tray icons: the icon then has to be added again.
    private static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    private readonly HwndSource _window;
    private readonly AppMenu _menu = new();
    private readonly DispatcherTimer _retry = new() { Interval = RetryEvery };
    private readonly DispatcherTimer _menuWait = new() { Interval = MenuDelay };
    private bool _added;
    private IntPtr _icon;   // the picture shown; ours to destroy when replaced

    /// <summary>Raised on a left click (or Enter/Space on the icon from the keyboard).</summary>
    public event Action? Clicked;

    // What a click on the notification last sent does (ShowNotification's onClick).
    private Action? _notificationClick;

    public TrayIcon()
    {
        // A hidden top-level window (no WS_VISIBLE). Not a "message-only" window: those
        // don't get the TaskbarCreated broadcast.
        _window = new HwndSource(new HwndSourceParameters("AgentLine tray")
        {
            WindowStyle = 0,
            ExtendedWindowStyle = WS_EX_TOOLWINDOW,
            Width = 0,
            Height = 0,
        });
        _window.AddHook(WndProc);

        // Right at login the tray may not be ready yet, and adding fails: try again shortly.
        _retry.Tick += (_, _) => Add();
        _menuWait.Tick += (_, _) =>
        {
            _menuWait.Stop();
            OpenMenu();
        };
        Theme.Changed += OnThemeChanged;
        Add();
    }

    private void Add()
    {
        var data = MakeData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = NewIcon();
        data.szTip = "AgentLine";
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        if (_added)
        {
            // Version 4: clicks arrive as plain events (select, context menu) with the
            // event in the low word of lParam.
            data.uVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIcon(NIM_SETVERSION, ref data);
            _retry.Stop();
        }
        else
        {
            _retry.Start();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            int evt = (int)(lParam.ToInt64() & 0xFFFF);
            if (evt is NIN_SELECT or NIN_KEYSELECT)
            {
                Clicked?.Invoke();
                handled = true;
            }
            else if (evt == NIN_BALLOONUSERCLICK)
            {
                _notificationClick?.Invoke();
                handled = true;
            }
            else if (evt == WM_CONTEXTMENU)   // right-click, or the menu key / Shift+F10
            {
                // Not at once: an icon in the ^ overflow is clicked inside Windows' overflow
                // panel, which closes right after the click and takes focus back, and that
                // would close a menu opened at once. So wait for the panel to go first.
                _menuWait.Stop();
                _menuWait.Start();
                handled = true;
            }
        }
        else if (msg == TaskbarCreated)
        {
            _added = false;
            Add();
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Shows a Windows notification from AgentLine (on Windows 11 a "balloon" from a tray icon
    /// becomes a normal notification: it pops up in the corner, and Do not disturb holds it
    /// back). Windows doesn't keep it in the notification centre: once it fades it's gone
    /// (seen on Windows 11, for every tray-icon app). A new one replaces one still showing.
    /// Returns false if the tray icon isn't there (e.g. right after an Explorer restart).
    /// onClick runs if the user clicks it (each notification brings its own, so clicking an
    /// older kind can't do what a newer one meant).
    /// </summary>
    public bool ShowNotification(string title, string text, bool sound, Action? onClick = null)
    {
        if (!_added)
            return false;
        _notificationClick = onClick;
        var data = MakeData();
        data.uFlags = NIF_INFO;
        data.szInfoTitle = Cut(title, 63);
        data.szInfo = Cut(text, 255);
        data.dwInfoFlags = NIIF_NONE | (sound ? 0 : NIIF_NOSOUND);
        return Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    // The text fields have room for this many characters (plus the end marker).
    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "\u2026";

    // Light or dark taskbar now: show the matching picture.
    private void OnThemeChanged()
    {
        if (!_added)
            return;   // Add makes it with the right colours when it succeeds
        var data = MakeData();
        data.uFlags = NIF_ICON;
        data.hIcon = NewIcon();
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    /// <summary>
    /// Makes the tray picture for the current theme, at the size the tray uses at the
    /// taskbar's scale (16 px at 100%, 20 at 125%, ...), and keeps it in _icon in place of
    /// the old one.
    /// </summary>
    private IntPtr NewIcon()
    {
        IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
        uint dpi = taskbar != IntPtr.Zero ? GetDpiForWindow(taskbar) : 0;
        if (dpi == 0)
            dpi = GetDpiForSystem();
        int size = GetSystemMetricsForDpi(SM_CXSMICON, dpi);

        IntPtr icon = LoadIcoImage(Theme.IsLight ? "TrayLight.ico" : "TrayDark.ico", size);
        if (_icon != IntPtr.Zero)
            DestroyIcon(_icon);
        _icon = icon;
        return icon;
    }

    /// <summary>
    /// Loads the image of <paramref name="size"/> pixels (or the next larger, which Windows
    /// shrinks) from one of the .ico files built into the app (Assets/Icons).
    /// </summary>
    private static IntPtr LoadIcoImage(string file, int size)
    {
        using var stream = System.Windows.Application.GetResourceStream(
            new Uri($"pack://application:,,,/Assets/Icons/{file}")).Stream;
        using var memory = new System.IO.MemoryStream();
        stream.CopyTo(memory);
        byte[] ico = memory.ToArray();

        // An .ico starts with a 6-byte header (the image count at byte 4), then 16 bytes per
        // image: width (0 means 256), ..., data length at +8 and data offset at +12.
        int count = BitConverter.ToUInt16(ico, 4);
        int Width(int i) => ico[6 + 16 * i] == 0 ? 256 : ico[6 + 16 * i];
        int pick = -1;
        for (int i = 0; i < count; i++)
        {
            bool bigEnough = Width(i) >= size;
            if (pick < 0
                || (bigEnough && (Width(pick) < size || Width(i) < Width(pick)))   // closest from above
                || (!bigEnough && Width(pick) < size && Width(i) > Width(pick)))   // else the largest
                pick = i;
        }
        int length = BitConverter.ToInt32(ico, 6 + 16 * pick + 8);
        int offset = BitConverter.ToInt32(ico, 6 + 16 * pick + 12);
        byte[] image = ico[offset..(offset + length)];
        return CreateIconFromResourceEx(image, image.Length, true, 0x00030000, size, size, 0);
    }

    private void OpenMenu()
    {
        _menu.Refresh();
        // As for the box's menu: without focus, a menu doesn't hear about clicks elsewhere and
        // would stay open. Windows lets us take it, because the user just clicked our icon.
        SetForegroundWindow(_window.Handle);
        _menu.Menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        _menu.Menu.IsOpen = true;
    }

    public void Dispose()
    {
        _retry.Stop();
        _menuWait.Stop();
        Theme.Changed -= OnThemeChanged;
        _menu.Menu.IsOpen = false;
        if (_added)
        {
            var data = MakeData();
            Shell_NotifyIcon(NIM_DELETE, ref data);   // else it lingers until the mouse passes over it
            _added = false;
        }
        if (_icon != IntPtr.Zero)
            DestroyIcon(_icon);
        _window.Dispose();
    }

    private NOTIFYICONDATA MakeData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = IconId,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    // ---- Win32 ----

    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const int SM_CXSMICON = 49;
    private const int NIF_MESSAGE = 0x01, NIF_ICON = 0x02, NIF_TIP = 0x04, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const int NIIF_NONE = 0x00, NIIF_NOSOUND = 0x10;
    private const int NOTIFYICON_VERSION_4 = 4;
    private const int NIN_SELECT = 0x0400, NIN_KEYSELECT = 0x0401, NIN_BALLOONUSERCLICK = 0x0405;
    private const int WM_CONTEXTMENU = 0x007B;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? windowName);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconFromResourceEx(byte[] data, int size, bool isIcon, int version,
        int width, int height, int flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
