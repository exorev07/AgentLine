using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AgentLine;

/// <summary>How much of the widget a crowded taskbar leaves room for (MainWindow.Room).</summary>
public enum WidgetRoom
{
    Enough,     // full or narrowed: still shows text
    LogoOnly,   // only the logo fits
    None,       // not even the logo: hidden
}

public partial class MainWindow : Window
{
    // Box size and gap to the tray, in DIPs. Converted to pixels with the taskbar's DPI scale.
    // The width follows the second line's text (see UpdateWidth), within these limits.
    private const double MinBoxWidth = 220;
    private const double MaxBoxWidth = 270;
    private const double WidthStep = 10;
    private const double BoxHeight = 40;
    private const double GapToTray = 8;
    private const double GapToButtons = 8;      // to the taskbar's last app button
    private const double ShrunkWidth = 150;     // narrowest box with text; below it, the logo alone
    private const double SmallTaskbar = 44;     // a taskbar lower than this gets one line of text
    private const double TaskbarMargin = 4;     // top + bottom, on a small taskbar
    // Inside the box: none on the left, where the logo's tile meets the edge; on the right the
    // same as the gap between the tile and the text (Row's left margin in the XAML).
    private static readonly Thickness TextPadding = new(0, 0, 8, 0);

    // How often the backup re-scan of the state folder runs, in timer ticks (seconds).
    private const int PollEveryTicks = 5;

    // Hover flyout: how long the mouse rests on the box before it opens, and how long it may
    // be away from both box and flyout before it closes (so crossing the gap is fine).
    private static readonly TimeSpan HoverOpenDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan HoverCloseDelay = TimeSpan.FromMilliseconds(300);

    private IntPtr _hwnd;
    private readonly SessionStore _store = new();
    private readonly TaskbarRoom _room;   // where the taskbar's app buttons end
    private RowLayout _layout = RowLayout.TwoLines;
    private readonly FlyoutWindow _flyout;   // created after the box, so WPF sees the box as the main window
    private List<SessionState> _sessions = new();   // what's shown, most important first
    private bool _hasSession;   // the box only shows while an agent session is open
    private bool _menuOpen;   // the right-click menu is open
    private readonly AppMenu _menu = new();
    // A hidden top-level window that takes the foreground while the menu is open (see
    // Box_ContextMenuOpening). The box itself can't: it's a child of the taskbar.
    private readonly HwndSource _menuOwner = new(new HwndSourceParameters("AgentLine menu")
    {
        WindowStyle = 0,   // no WS_VISIBLE: never shown
        ExtendedWindowStyle = WS_EX_TOOLWINDOW,   // kept out of Alt+Tab
        Width = 0,
        Height = 0,
    });
    private bool _paused;   // the user chose to hide the box (menu: Show the widget)
    private bool _startingOver;   // Windows refused to attach this box; it's being replaced
    private int _ticks;
    private double _boxWidth = MinBoxWidth;
    private string _widthKey = "";   // which session and state the current width was worked out for

    // Once a second: re-place the box (the tray's width changes as icons come and go, and the
    // taskbar may have been recreated), redraw so elapsed time ticks, and now and then re-scan.
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    // Runs while the mouse is on the box or the flyout is open: opens and closes the flyout.
    // Checking the mouse position is simpler and steadier than juggling enter/leave events
    // across two windows with a gap between them.
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private DateTime _hoverStarted;
    private DateTime? _leftAt;   // when the mouse left the box and the flyout, while it's open
    private bool _fadingAfterLeave;   // the flyout is fading out because the mouse left it

    // Windows calls this whenever another window comes to the front; used to close the
    // right-click menu when the user moves on. The delegate is kept in a field so the garbage
    // collector doesn't free it while Windows still holds a pointer to it.
    private readonly WinEventProc _foregroundChanged;
    private IntPtr _winEventHook;

    /// <summary>
    /// Raised once when the box is finished: closed by App, or its window destroyed along with
    /// the taskbar (Explorer restarted), after which App makes a new box. App listens to this,
    /// not to Closed: when Explorer destroys the taskbar while the box is in the middle of a
    /// Win32 call, WPF never raises Closed.
    /// </summary>
    public event Action? Gone;

    // Set once the box has cleaned up after itself (see IsGone and Finish).
    private bool _closed;

    /// <summary>
    /// True once the box's window is gone. Explorer can destroy the taskbar, and the box with
    /// it, in the middle of PlaceOnTaskbar: calls like SetParent and SetWindowPos let Windows
    /// deliver the destroy message right then. WPF then refuses (throws) if the window is shown
    /// or hidden, and doesn't raise Closed at all, so Windows is asked whether the window still
    /// exists as well.
    /// </summary>
    private bool IsGone => _closed || (_hwnd != IntPtr.Zero && !IsWindow(_hwnd));

    /// <summary>
    /// The taskbar this box sits on, for its whole life: the main one, or another screen's
    /// (Settings: Show the widget on). App makes one box per taskbar it wants, and throws a
    /// box away when its taskbar is no longer wanted or has gone.
    /// </summary>
    public IntPtr TaskbarHandle { get; }

    /// <summary>
    /// Whether the crowded taskbar has squeezed the widget down to its logo or out altogether,
    /// for the one-time tip (App) and the settings window. Enough while no session is shown
    /// (nothing to tell then), and on a side taskbar, where the logo alone is by design.
    /// </summary>
    public WidgetRoom Room { get; private set; } = WidgetRoom.Enough;

    public MainWindow(IntPtr taskbar)
    {
        TaskbarHandle = taskbar;
        _room = new TaskbarRoom(taskbar);
        // The app buttons moved (or the first measurement since the box showed came in):
        // re-place now rather than at the next tick. Raised on a background thread.
        _room.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            if (!_closed && _hwnd != IntPtr.Zero)
                PlaceOnTaskbar();
        });
        InitializeComponent();
        Row.DropModelWhenCramped();   // a crowded taskbar narrows the box: cut the project first
        Row.MonospaceLineTwo();       // project | model in the time's font
        Row.BriefTimes();             // "Now", "12m ago": the box is short of room
        Row.MoveLogoInto(LogoTile, TileWash);   // the logo sits in the tile at the box's left edge
        _flyout = new FlyoutWindow();
        _foregroundChanged = OnForegroundChanged;

        // Right-click: the app menu, the same as the tray icon's.
        Box.ContextMenu = _menu.Menu;
        _menu.Menu.Opened += (_, _) => _menuOpen = true;
        _menu.Menu.Closed += (_, _) => _menuOpen = false;

        _store.Changed += Render;
        Settings.Changed += OnSettingsChanged;
        ApplySettings();
        _store.Poll();

        _timer.Tick += (_, _) =>
        {
            PlaceOnTaskbar();
            if (IsGone)
            {
                Finish();   // the taskbar went away, taking the box with it
                return;
            }
            if (++_ticks % PollEveryTicks == 0)
                _store.Poll();   // also redraws
            else
                Render();
        };

        _hoverTimer.Tick += (_, _) => CheckHover();
        _flyout.MouseEnter += (_, _) => ReturnDuringFade();
        // The panel stays open after a click (it's topmost, so the window comes up behind it),
        // so several sessions can be brought up one after another. It closes as usual once the
        // mouse leaves it.
        _flyout.SessionClicked += session => TerminalWindow.Focus(session);
    }

    // Called once the native window exists, before it is shown.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;

        // NOACTIVATE: clicking the box never steals focus from the app you're typing in.
        // TOOLWINDOW: keeps it out of Alt+Tab until it becomes part of the taskbar.
        int exStyle = GetWindowLong(_hwnd, GWL_EXSTYLE);
        SetWindowLong(_hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);

        PlaceOnTaskbar();
        _timer.Start();

        // OUTOFCONTEXT: Windows delivers the event to this thread's message loop, which WPF runs.
        _winEventHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
            _foregroundChanged, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    }

    protected override void OnClosed(EventArgs e)
    {
        Finish();
        base.OnClosed(e);
    }

    /// <summary>
    /// Stops everything the box started and raises Gone, once. Runs from OnClosed, or from the
    /// timer when the window has vanished without WPF closing it.
    /// </summary>
    private void Finish()
    {
        if (_closed)
            return;
        _closed = true;
        _timer.Stop();
        _hoverTimer.Stop();
        if (_winEventHook != IntPtr.Zero)
            UnhookWinEvent(_winEventHook);
        Settings.Changed -= OnSettingsChanged;
        _store.Dispose();
        _room.Dispose();
        _flyout.Close();
        _menuOwner.Dispose();
        Gone?.Invoke();
    }

    // What the box shows, from the settings window.
    private void ApplySettings()
    {
        Settings s = Settings.Current;
        Row.SetParts(s.ShowProject, s.ShowModel, s.ShowTime);
    }

    private void OnSettingsChanged()
    {
        if (_closed)
            return;
        ApplySettings();
        _widthKey = "";   // lets the box shrink now if a part was turned off
        Render();
        if (_hwnd != IntPtr.Zero)
            PlaceOnTaskbar();   // Widget size changes the layout at once, not at the next tick
    }

    private void Render()
    {
        bool hadSession = _hasSession;
        string key = ShowCurrentSession();
        // A finished session is green until the user has seen it (DoneSeen): a newly finished
        // one is looked at at once, the rest every two seconds. Redraws again if that changes.
        DoneSeen.Check(_sessions, Render);
        UpdateWidth(key);

        // Show or hide the box at once when the first session opens or the last one ends.
        if (_hasSession != hadSession && _hwnd != IntPtr.Zero)
            PlaceOnTaskbar();

        if (_flyout.IsOpen)
        {
            if (FlyoutHasMore)
                _flyout.Update(_sessions, DateTimeOffset.UtcNow);
            else
                CloseFlyout();   // the last session ended
        }
    }

    /// <summary>
    /// Fills in the box for the session it should show. Returns a key naming that session
    /// and its state, so the width can tell when what's shown has really changed.
    /// </summary>
    private string ShowCurrentSession()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        // Unused ("Ready") sessions are left out entirely if the user chose so.
        _sessions = SessionState.Ordered(
            _store.Sessions.Where(s => Settings.Current.ShowReadySessions || !s.IsReady), now);

        // Sessions besides the one shown, as a "+2" on the right. Hovering lists them all.
        // Not when only the logo shows: there's no room, and hovering lists every session.
        // Ready sessions (never prompted, e.g. tabs VS Code restores) don't count; they're
        // still listed in the hover panel.
        int others = _sessions.Skip(1).Count(s => !s.IsReady);
        OthersPanel.Visibility = others > 0 && _layout != RowLayout.LogoOnly && Settings.Current.ShowOtherCount
            ? Visibility.Visible : Visibility.Collapsed;
        OthersText.Text = $"+{others}";

        _hasSession = _sessions.Count > 0;
        if (!_hasSession)
        {
            // No agent session open: the box is hidden (see PlaceOnTaskbar).
            Row.StopPulse();
            return "none";
        }
        // The amber flash runs forever: not while the box is hidden (paused, or no room), where
        // it would keep WPF drawing frames for nothing. The first redraw once it shows starts it.
        Row.FlashAllowed = Visibility == Visibility.Visible;
        return Row.Show(_sessions[0], now);
    }

    /// <summary>
    /// Sizes the box to fit line 2 (project, model, time) and the "+N", between the min and
    /// max widths. Line 1 doesn't count: the action changes on every tool call and is simply
    /// cut short. The width moves in 10 px steps, grows at once, and only shrinks when a
    /// different session or state is shown, so the box doesn't twitch as the clock ticks.
    /// </summary>
    private void UpdateWidth(string key)
    {
        double needed = TextPadding.Left + TextPadding.Right
            + Box.BorderThickness.Left + Box.BorderThickness.Right
            + SessionRow.NaturalWidth(LogoTile) + Row.Margin.Left   // the logo's tile and the gap after it
            + Row.LineTwoWidth() + SessionRow.NaturalWidth(OthersPanel);
        // Round up to the next step; the +1 leaves room for rounding in WPF's own layout.
        double width = Math.Clamp(Math.Ceiling((needed + 1) / WidthStep) * WidthStep, MinBoxWidth, MaxBoxWidth);

        if (width > _boxWidth || key != _widthKey)
        {
            _widthKey = key;
            if (width != _boxWidth)
            {
                _boxWidth = width;
                if (_hwnd != IntPtr.Zero)   // the first render runs before the window exists
                    PlaceOnTaskbar();
            }
        }
    }

    /// <summary>
    /// Puts the box just left of the tray's ^ button, centred vertically on the taskbar (on a
    /// left or right taskbar: just above the tray). The box is a child window of the taskbar
    /// (like FluentFlyout's widget), so Windows layers it with the taskbar: it stays on it when
    /// the Start menu raises the taskbar, and a fullscreen app covers both. Works in physical
    /// pixels, as Win32 positions are.
    /// </summary>
    private void PlaceOnTaskbar()
    {
        if (IsGone || _startingOver)
            return;
        Room = WidgetRoom.Enough;   // set below once the box is actually placed

        // Hidden while no agent session is open, while the user has hidden it (menu),
        // while there's no taskbar to sit on (e.g. while Explorer restarts), and when the app
        // buttons leave no room at all.
        if (Taskbar.FindByHandle(TaskbarHandle) is not Taskbar.Info tb)
        {
            HideBox();
            return;
        }
        // Attached even while hidden: a box first shown as a normal window and only made a
        // taskbar child later draws nothing at all (attached, placed and "visible", but fully
        // transparent). That happened whenever the app started with no session open, as at
        // login, and was the blank box after a reboot.
        if (!AttachTo(tb.Handle))
        {
            StartOver();
            return;
        }
        // Where the app buttons end is only measured while the box can show (TaskbarRoom.Active).
        _room.Active = _hasSession && !_paused;
        if (!_hasSession || _paused)
        {
            HideBox();
            return;
        }

        // An auto-hide taskbar slides off the screen and takes the box (its child) with it,
        // so there's nothing to do here except not leave the flyout floating on its own.
        if (!tb.IsShown)
            CloseFlyout();

        if (ChoosePlace(tb) is not (RowLayout layout, var place))
        {
            Room = WidgetRoom.None;
            HideBox();
            return;
        }
        // A logo the user chose (Widget size) isn't a crowded taskbar, so no tip or banner.
        if (layout == RowLayout.LogoOnly && !tb.IsVertical && Settings.Current.WidgetSize != WidgetSize.LogoOnly)
            Room = WidgetRoom.LogoOnly;
        SetLayout(layout);

        // A child window is placed relative to its parent's top-left corner.
        var pos = new POINT { X = place.Left, Y = place.Top };
        ScreenToClient(tb.Handle, ref pos);

        // Only when something changed: the box already in place and not covered by the
        // taskbar's own windows is left alone.
        Taskbar.Rect now = BoxBounds();
        bool inPlace = now.Left == place.Left && now.Top == place.Top
            && now.Width == place.Width && now.Height == place.Height
            && !CoveredByTaskbarWindow(tb.Handle);
        // HWND_TOP: above the taskbar's own child windows, which would otherwise cover it.
        // ASYNCWINDOWPOS: the taskbar belongs to Explorer; don't wait on it if it's busy.
        if (!inPlace)
            SetWindowPos(_hwnd, HWND_TOP, pos.X, pos.Y, place.Width, place.Height, SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
        if (!IsGone)   // the taskbar may have gone, and the box with it, during the calls above
            Visibility = Visibility.Visible;
    }

    private void HideBox()
    {
        if (IsGone)
            return;
        if (_menuOpen)
            Box.ContextMenu.IsOpen = false;
        CloseFlyout();
        Row.StopPulse();
        Visibility = Visibility.Hidden;
    }

    /// <summary>
    /// Works out how much of the session the box shows, and where, in screen pixels. Null when
    /// even the logo doesn't fit. The box keeps clear of the taskbar's app buttons, which can
    /// reach far to the right when they're centred and many apps are open, or at a larger scale:
    /// it narrows first (the project cut short, then the model left out, see
    /// SessionRow.DropModelWhenCramped), then shows the logo alone.
    /// Sizes are in DIPs, scaled by the taskbar's DPI (the box takes on its parent's DPI, so
    /// WPF draws the inside at the same scale).
    /// </summary>
    private (RowLayout, Taskbar.Rect)? ChoosePlace(Taskbar.Info tb)
    {
        int Px(double dips) => (int)Math.Round(dips * tb.Scale);
        TaskbarRoom.Space? space = _room.FreeSpace(tb);   // null: not known yet, assume there's room
        int? buttonsEnd = space?.ButtonsEnd;
        // The box's far edge: just before the tray, or before the Widgets button when that
        // sits next to the tray (left-aligned app buttons).
        int? before = space?.Before;

        if (tb.IsVertical)
        {
            // Too narrow for text: a logo square, centred across the taskbar, above the tray.
            int side = Math.Min(Px(BoxHeight), tb.Bounds.Width - Px(TaskbarMargin));
            int bottom = (before ?? tb.Tray.Top) - Px(GapToTray);
            if (buttonsEnd is int end && bottom - side < end + Px(GapToButtons))
                return null;
            int left = tb.Bounds.Left + (tb.Bounds.Width - side) / 2;
            return (RowLayout.LogoOnly, MakeRect(left, bottom - side, side, side));
        }

        // A small taskbar only has room for one line of text.
        RowLayout layout = RowLayout.TwoLines;
        int height = Px(BoxHeight);
        if (tb.Bounds.Height < Px(SmallTaskbar))
        {
            layout = RowLayout.OneLine;
            height = tb.Bounds.Height - Px(TaskbarMargin);
        }

        // On one line the width can't follow line 2, so it stays at the minimum.
        int right = (before ?? tb.Tray.Left) - Px(GapToTray);
        int room = buttonsEnd is int e ? right - (e + Px(GapToButtons)) : int.MaxValue;
        int wanted = Px(layout == RowLayout.TwoLines ? _boxWidth : MinBoxWidth);
        int width;
        if (Settings.Current.WidgetSize == WidgetSize.LogoOnly)
        {
            // The user chose the logo alone: a square, whatever the room (hidden if even that won't fit).
            if (room < height)
                return null;
            layout = RowLayout.LogoOnly;
            width = height;
        }
        else if (room >= wanted)
            width = wanted;
        else if (room >= Px(ShrunkWidth))
            width = Px(Math.Floor(room / tb.Scale / WidthStep) * WidthStep);   // in 10-DIP steps, rounded down
        else if (room >= height)
        {
            layout = RowLayout.LogoOnly;
            width = height;   // a square
        }
        else
            return null;

        int top = tb.Bounds.Top + (tb.Bounds.Height - height) / 2;
        return (layout, MakeRect(right - width, top, width, height));
    }

    private static Taskbar.Rect MakeRect(int left, int top, int width, int height) =>
        new() { Left = left, Top = top, Right = left + width, Bottom = top + height };

    /// <summary>Switches the box between two lines, one line and the logo alone.</summary>
    private void SetLayout(RowLayout layout)
    {
        if (layout == _layout)
            return;
        _layout = layout;
        Row.SetLayout(layout);
        // The logo alone sits in the middle of a square, with no room taken by padding. The tile
        // then spans the whole box (so the logo is centred in it) and takes the box's own colour,
        // and the empty text row takes no room.
        bool logoOnly = layout == RowLayout.LogoOnly;
        Box.Padding = logoOnly ? new Thickness(0) : TextPadding;
        foreach (var layer in new[] { TileBack, TileWash, LogoTile })
            System.Windows.Controls.Grid.SetColumnSpan(layer, logoOnly ? 3 : 1);
        if (logoOnly)
            TileBack.Background = System.Windows.Media.Brushes.Transparent;
        else
            TileBack.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "WidgetTileBrush");
        // The state's tint covers the whole square then, so it's rounded on every corner like the box.
        TileWash.CornerRadius = logoOnly ? new CornerRadius(4) : new CornerRadius(4, 0, 0, 4);
        Row.Visibility = logoOnly ? Visibility.Collapsed : Visibility.Visible;
        if (!logoOnly)
            Row.Remeasure();   // its insides were sized while hidden; see Remeasure
        ShowCurrentSession();   // redraws: the "+N" comes and goes
    }

    /// <summary>
    /// Whether there's anything for the hover panel to show. It always shows more than the box:
    /// the whole action, the folder and the turn's stats, so it opens for a single session too.
    /// </summary>
    private bool FlyoutHasMore => _sessions.Count > 0;

    /// <summary>
    /// Makes the box a child window of the taskbar, if it isn't yet. A child window has the
    /// WS_CHILD style instead of WS_POPUP (a free-floating window). Returns false if Windows
    /// refused, as when AgentLine is started from the Start menu's search while Start is open.
    /// </summary>
    private bool AttachTo(IntPtr taskbar)
    {
        IntPtr parent = GetParent(_hwnd);
        if (parent == taskbar)
            return true;
        // Already a child of another window: never moved from one taskbar to another (a box
        // re-parented after it has shown may draw nothing, see PlaceOnTaskbar). A new box comes
        // instead. Not expected, as each box keeps to its own taskbar's handle.
        if (parent != IntPtr.Zero)
            return false;
        int style = GetWindowLong(_hwnd, GWL_STYLE);
        SetWindowLong(_hwnd, GWL_STYLE, (style & ~WS_POPUP) | WS_CHILD);
        SetParent(_hwnd, taskbar);
        if (GetParent(_hwnd) == taskbar)
        {
            _attachRefused = false;
            return true;
        }
        // Not an error as such (a new box comes), but worth knowing about if it happens. Seen
        // with error 87 while the taskbar is the foreground window or Start/Search is open:
        // Windows then moves it into another window band, and a normal app's window can't be
        // made its child. A new box is tried every 2 s until that ends, so this is written
        // once per run of refusals, not every time.
        if (!_attachRefused)
            ErrorLog.Write("Attaching the widget to the taskbar", null,
                $"Windows refused (error {Marshal.GetLastWin32Error()}), so a new widget was made. " +
                "Trying again every 2 seconds; this is written once until it works.");
        _attachRefused = true;
        return false;
    }

    // Static: each refusal throws the box away and a new one tries next (see StartOver).
    private static bool _attachRefused;

    /// <summary>
    /// Throws this box away, unseen, and lets App make a new one (in 2 s, as after an Explorer
    /// restart). Used when Windows refused to make it a taskbar child: a box that has shown
    /// as a normal window never draws once it is attached later (the blank box).
    /// </summary>
    private void StartOver()
    {
        if (_startingOver)
            return;
        _startingOver = true;
        Opacity = 0;   // not even a flash of it where it is now
        // Not from inside this call: it may run while WPF is still showing the window.
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsGone)
                Close();   // App makes a new box
        });
    }

    private void OnForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild,
        uint thread, uint time)
    {
        // Another app came to the front (our own windows are skipped), so the user has moved on.
        // Windows calls this directly, outside WPF's own error handling, so an error here would
        // end the app at once. Catch it and raise it again as a normal UI-thread error, which
        // App's safety net handles. The work itself still runs here and now, as it always has,
        // so the menu's open/close timing doesn't change.
        try
        {
            if (_menuOpen && !_closed)
                Box.ContextMenu.IsOpen = false;
        }
        catch (Exception ex)
        {
            var error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            Dispatcher.BeginInvoke(error.Throw);
        }
    }

    // ---- Click and hover ----

    // Left click: bring the shown session's terminal (or VS Code) to the front. Windows lets
    // us hand over the foreground because the user has just clicked our window.
    private void Box_Click(object sender, MouseButtonEventArgs e)
    {
        CloseFlyout();
        if (_sessions.Count > 0)
            TerminalWindow.Focus(_sessions[0]);
    }

    private void Box_MouseEnter(object sender, MouseEventArgs e)
    {
        if (ReturnDuringFade())
            return;
        if (_hoverTimer.IsEnabled)
            return;
        _hoverStarted = DateTime.UtcNow;
        _hoverTimer.Start();
    }

    // The mouse came back over the box or the flyout while it fades out after a leave: bring
    // it straight back. Called on entering either (at once), and by the 100 ms check, as the
    // fade is about as short as one check.
    private bool ReturnDuringFade()
    {
        if (!_fadingAfterLeave || !_flyout.IsClosing)
            return false;
        _fadingAfterLeave = false;
        OpenFlyout();
        return true;
    }

    private void CheckHover()
    {
        GetCursorPos(out POINT p);

        if (_fadingAfterLeave)
        {
            if (_flyout.IsClosing)
            {
                // Back over the box or the fading flyout before it's gone: bring it straight
                // back rather than letting it vanish and reappear after the hover delay.
                if (OverBoxOrFlyout(p))
                    ReturnDuringFade();
                return;
            }
            // Gone. From here it's a fresh hover: the delay counts from now if over the box.
            _fadingAfterLeave = false;
            _hoverStarted = DateTime.UtcNow;
        }

        if (!_flyout.IsOpen)
        {
            if (!Contains(BoxBounds(), p))
            {
                _hoverTimer.Stop();   // left before the delay was up
                return;
            }
            if (DateTime.UtcNow - _hoverStarted >= HoverOpenDelay)
                OpenFlyout();
            return;
        }

        // Open: stays while the mouse is over the box, the flyout, or the gap between them.
        if (OverBoxOrFlyout(p))
            _leftAt = null;
        else if (_leftAt == null)
            _leftAt = DateTime.UtcNow;
        else if (DateTime.UtcNow - _leftAt >= HoverCloseDelay)
        {
            CloseFlyout();
            // Keep watching while it fades, in case the mouse comes straight back.
            _fadingAfterLeave = true;
            _hoverTimer.Start();
        }
    }

    /// <summary>
    /// Whether the mouse is over the box, the flyout, or the gap straight between them. Not
    /// the whole rectangle around both: the flyout is wider than the box, and that rectangle
    /// took in a stretch of the taskbar beside the box, where the flyout then never closed.
    /// The gap is the part of the space between them that both face: the box's width (or,
    /// beside a side taskbar, its height) wherever their sides overlap.
    /// </summary>
    private bool OverBoxOrFlyout(POINT p)
    {
        Taskbar.Rect box = BoxBounds(), fly = _flyout.Bounds;
        if (Contains(box, p) || Contains(fly, p))
            return true;
        // Above or below each other: a column as wide as their overlap.
        var column = new Taskbar.Rect
        {
            Left = Math.Max(box.Left, fly.Left),
            Right = Math.Min(box.Right, fly.Right),
            Top = Math.Min(box.Top, fly.Top),
            Bottom = Math.Max(box.Bottom, fly.Bottom),
        };
        // Side by side (a left or right taskbar): a row as tall as their overlap.
        var row = new Taskbar.Rect
        {
            Left = Math.Min(box.Left, fly.Left),
            Right = Math.Max(box.Right, fly.Right),
            Top = Math.Max(box.Top, fly.Top),
            Bottom = Math.Min(box.Bottom, fly.Bottom),
        };
        // A rectangle whose sides cross (no overlap) contains nothing, so the unused one is harmless.
        return Contains(column, p) || Contains(row, p);
    }

    private void OpenFlyout()
    {
        // Only when it shows more than the box, not over the right-click menu, and not
        // while an auto-hide taskbar is sliding away.
        if (!FlyoutHasMore || _menuOpen || !IsVisible || Taskbar.FindByHandle(TaskbarHandle) is not Taskbar.Info tb
            || !tb.IsShown)
        {
            _hoverTimer.Stop();
            return;
        }
        _leftAt = null;
        _flyout.Open(_sessions, DateTimeOffset.UtcNow, BoxBounds(), tb);
    }

    private void CloseFlyout()
    {
        _hoverTimer.Stop();
        _leftAt = null;
        _fadingAfterLeave = false;   // closed for another reason (a click, the menu, ...): stays closed
        if (_flyout.IsOpen)
            _flyout.Dismiss();
    }

    /// <summary>
    /// Whether one of the taskbar's own windows (Explorer's, e.g. the one drawing the app
    /// buttons) sits in front of the box, and would hide it. Windows of other apps that also
    /// make themselves taskbar children are ignored: FluentFlyout puts a see-through window
    /// over the whole taskbar and brings it to the front every 1.5 s or so. Bringing the box
    /// back in front of it every second made the two swap places over and over, and the
    /// widget flickered with each swap. Behind a see-through window it shows just the same.
    /// </summary>
    private bool CoveredByTaskbarWindow(IntPtr taskbar)
    {
        GetWindowThreadProcessId(taskbar, out uint explorer);
        // GW_HWNDPREV walks the box's siblings from the box towards the front.
        for (IntPtr w = GetWindow(_hwnd, GW_HWNDPREV); w != IntPtr.Zero; w = GetWindow(w, GW_HWNDPREV))
        {
            GetWindowThreadProcessId(w, out uint owner);
            if (owner == explorer && IsWindowVisible(w))
                return true;
        }
        return false;
    }

    private Taskbar.Rect BoxBounds()
    {
        GetWindowRect(_hwnd, out Taskbar.Rect r);
        return r;
    }

    private static bool Contains(Taskbar.Rect r, POINT p) =>
        p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

    // ---- Right-click menu ----

    // The box never takes focus, and a menu opened from an app without focus doesn't hear
    // about clicks elsewhere or keys, so it would stay open. So just before the menu opens,
    // bring one of our windows to the front (Windows allows it because the user has just
    // clicked us): a click anywhere else then closes the menu, and Esc and the arrow keys
    // reach it. That window is _menuOwner, as the tray icon's menu does with its own: asking
    // for the box itself, a child of the taskbar, made the taskbar the foreground window, and
    // the keys went to Explorer.
    // This runs before the menu exists; focusing after it opens would close it straight away.
    private void Box_ContextMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
    {
        _menuOpen = true;
        CloseFlyout();
        _menu.Refresh();
        SetForegroundWindow(_menuOwner.Handle);
    }

    /// <summary>
    /// Hides the box while <paramref name="paused"/> (the user unticked "Show the widget"), even
    /// with sessions open. The app keeps running, with its tray icon.
    /// </summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (_hwnd != IntPtr.Zero)
            PlaceOnTaskbar();   // hides or shows it now
    }

    /// <summary>
    /// Closes the box, as far as it still can: after an unexpected error, when its taskbar is
    /// no longer wanted, or on Exit. App has already stopped listening to it.
    /// </summary>
    public void Abandon()
    {
        try
        {
            if (!IsGone)
                Close();
        }
        finally
        {
            Finish();   // in case Close failed before it got there
        }
    }


    // ---- Win32 ----

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_CHILD = 0x40000000;
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_ASYNCWINDOWPOS = 0x4000;

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild,
        uint thread, uint time);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    private const uint GW_HWNDPREV = 3;

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Taskbar.Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module,
        WinEventProc proc, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);
}
