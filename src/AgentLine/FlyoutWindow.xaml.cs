using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentLine;

/// <summary>
/// The hover panel: the session the box shows, in full (SessionDetails), then every other
/// open session as a row, in the same order the box picks from (needs you, working, the rest).
/// Clicking either brings that session's window to the front; the panel stays open. Resting the mouse on a row
/// opens it to the same full details (FlyoutRow), until the mouse leaves the rows. MainWindow decides when the panel opens and
/// closes.
/// </summary>
public partial class FlyoutWindow : Window
{
    // Sizes in DIPs, like the box.
    private const double FlyoutWidth = 360;
    private const double GapToTaskbar = 8;
    private const double PanelInset = 1 + 4;   // the panel's border and padding, each side

    // How long the mouse rests on a row before it opens. Passing over rows (on the way from the
    // widget to the top block, say) opens nothing, so the panel doesn't jump about.
    private static readonly TimeSpan RowOpenDelay = TimeSpan.FromMilliseconds(300);
    private readonly DispatcherTimer _rowTimer = new() { Interval = RowOpenDelay };
    private FlyoutRow? _pendingRow;   // the row the mouse is resting on, until the delay is up
    private readonly List<FlyoutRow> _rows = new();

    // Opening and closing, like Windows 11's own taskbar flyouts: the panel slides out of the
    // taskbar's side by a few DIPs while it fades in, and fades out when it closes. Curve and
    // times follow WinUI's popup motion (decelerate 0.1,0.9,0.2,1; quick fades).
    private const double SlideDistance = 12;
    private const double SlideMs = 300;
    private const double FadeInMs = 100;
    private const double FadeOutMs = 100;

    private readonly IntPtr _hwnd;
    private readonly TranslateTransform _slide = new();
    private Vector _slideFrom;              // where this slide starts, in DIPs
    private Vector _slideFull;              // where a fresh slide starts: towards the taskbar (set by Place)
    private double _fromOpacity;
    private bool _closing;                  // fading out; hidden at the end
    private bool _animating;
    private bool _useRefresh;
    private double _startMs = double.NaN;   // NaN until the first frame of a movement

    // Where it was opened, so it can be placed again when its height changes while open.
    private Taskbar.Rect _box;
    private Taskbar.Info? _tb;
    private int _height;   // the window's height in pixels, as last placed (room for an open row included)

    /// <summary>Raised when the top block or a row is clicked, with its session.</summary>
    public event Action<SessionState>? SessionClicked;

    public FlyoutWindow()
    {
        InitializeComponent();
        // Create the native window now (still hidden), so it can be placed before it shows.
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        Panel.RenderTransform = _slide;
        Closed += (_, _) =>
        {
            StopAnimation();
            _rowTimer.Stop();
        };
        MakeClickable(DetailsHost, () => Details.Session, restingKey: "RaisedBrush");
        // Over the top block: no row is about to open.
        DetailsHost.MouseEnter += (_, _) => CancelPendingRow();
        _rowTimer.Tick += (_, _) =>
        {
            _rowTimer.Stop();
            if (_pendingRow is not FlyoutRow row)
                return;
            _pendingRow = null;
            // The open row (if any) hands over: it closes as this one opens, in step.
            foreach (FlyoutRow other in _rows)
                if (other != row)
                    other.CloseAlongside();
            row.Open();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Same as the box: never takes focus, not in Alt+Tab.
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    /// <summary>Shown and not on its way out.</summary>
    public bool IsOpen => IsVisible && !_closing;

    /// <summary>Fading out: still on screen, and Open brings it back from where it is.</summary>
    public bool IsClosing => IsVisible && _closing;

    /// <summary>
    /// The panel's bounds on screen, in pixels, as drawn now. Not the whole window: it also holds
    /// see-through room for the slide (reaching into the taskbar) and for a row to open into,
    /// and the mouse there mustn't count as "over the flyout".
    /// </summary>
    public Taskbar.Rect Bounds
    {
        get
        {
            GetWindowRect(_hwnd, out Taskbar.Rect r);
            // Where WPF has laid out and drawn the panel inside the window, in DIPs, then pixels.
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            Point topLeft = Panel.TransformToAncestor(this).Transform(new Point(0, 0));
            int left = r.Left + (int)Math.Round(topLeft.X * scale);
            int top = r.Top + (int)Math.Round(topLeft.Y * scale);
            return new Taskbar.Rect
            {
                Left = left,
                Top = top,
                Right = left + (int)Math.Round(Panel.ActualWidth * scale),
                Bottom = top + (int)Math.Round(Panel.ActualHeight * scale),
            };
        }
    }

    /// <summary>
    /// Shows the flyout above the box, right edges lined up. Beside it, bottom edges lined up,
    /// when the taskbar is on the left or right of the screen.
    /// </summary>
    public void Open(IReadOnlyList<SessionState> sessions, DateTimeOffset now, Taskbar.Rect box, Taskbar.Info tb)
    {
        _box = box;
        _tb = tb;
        bool wasOpen = IsVisible;   // reopened while fading out: carry on from where it is
        Update(sessions, now);
        DetailsHost.SetResourceReference(Border.BackgroundProperty, "RaisedBrush");   // no hover left over from last time
        CancelPendingRow();
        foreach (FlyoutRow row in _rows)
        {
            row.Root.Background = Brushes.Transparent;
            if (!wasOpen)
                row.Close(instantly: true);   // every row starts closed
        }
        Place();

        if (wasOpen)
            _slideFrom = new Vector(_slide.X, _slide.Y);   // no jump back to the start
        else
        {
            _slideFrom = _slideFull;
            Panel.Opacity = 0;   // the first frame drawn must not show it whole
        }
        StartAnimation(closing: false);
        Show();   // ShowActivated=False, so it shows without taking focus
    }

    /// <summary>
    /// How tall the window needs to be, in pixels, slide room aside: the panel with every row
    /// closed, plus room for the tallest row to open into. So it stays the same while rows open
    /// and close; only the panel inside grows and shrinks (resizing a see-through window on every
    /// frame would flicker). The extra room is see-through, and clicks pass through it.
    /// </summary>
    private int MeasureHeight(Taskbar.Info tb)
    {
        Thickness margin = Panel.Margin;
        Panel.Margin = new Thickness(0);   // the slide's room is added in Place
        Panel.Measure(new Size(FlyoutWidth, double.PositiveInfinity));
        Panel.Margin = margin;
        double closed = Panel.DesiredSize.Height - _rows.Sum(r => r.ExtraHeight);
        double roomToOpen = _rows.Count == 0 ? 0 : _rows.Max(r => r.OpenHeight) - FlyoutRow.CollapsedHeight;
        return (int)Math.Ceiling((closed + roomToOpen) * tb.Scale);
    }

    /// <summary>
    /// Sizes and places the window for the panel's current content, next to the box it was
    /// opened from. Also used while open, when the content grows or shrinks (a session comes or
    /// goes, the action wraps onto another line).
    /// </summary>
    private void Place()
    {
        if (_tb is not Taskbar.Info tb)
            return;
        Taskbar.Rect box = _box;
        int width = (int)Math.Round(FlyoutWidth * tb.Scale);
        int height = MeasureHeight(tb);
        _height = height;
        int gap = (int)Math.Round(GapToTaskbar * tb.Scale);
        // Above the taskbar, or below it if the taskbar is at the top of its screen. On a
        // left or right taskbar, beside it. Kept on the taskbar's screen, not spilling onto
        // the one next to it.
        int x, y;
        if (tb.IsVertical)
        {
            x = tb.Bounds.Right + gap;
            if (x + width > tb.Monitor.Right)
                x = tb.Bounds.Left - gap - width;   // taskbar on the right
            y = Math.Max(tb.Monitor.Top, box.Bottom - height);
        }
        else
        {
            x = Math.Max(tb.Monitor.Left, box.Right - width);
            y = tb.Bounds.Top - gap - height;
            if (y < tb.Monitor.Top)
                y = tb.Bounds.Bottom + gap;
        }

        // The window reaches SlideDistance further towards the taskbar than the panel, so the
        // panel can slide out from there without being cut off by the window's edge. That
        // strip is see-through, and Windows lets clicks through see-through parts of a
        // layered window (AllowsTransparency), so it doesn't block the taskbar under it.
        int slide = (int)Math.Round(SlideDistance * tb.Scale);
        // The panel sits at the window's edge nearest the taskbar and grows away from it when a
        // row opens: upwards, except below a top taskbar.
        Panel.VerticalAlignment = !tb.IsVertical && y >= tb.Bounds.Bottom
            ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        if (tb.IsVertical && x > tb.Bounds.Left)   // taskbar on the left: slides in from the left
        {
            x -= slide;
            Panel.Margin = new Thickness(SlideDistance, 0, 0, 0);
            _slideFull = new Vector(-SlideDistance, 0);
        }
        else if (tb.IsVertical)                    // on the right: from the right
        {
            Panel.Margin = new Thickness(0, 0, SlideDistance, 0);
            _slideFull = new Vector(SlideDistance, 0);
        }
        else if (y < tb.Bounds.Top)                // above the taskbar: rises from below
        {
            Panel.Margin = new Thickness(0, 0, 0, SlideDistance);
            _slideFull = new Vector(0, SlideDistance);
        }
        else                                       // below a top taskbar: drops from above
        {
            y -= slide;
            Panel.Margin = new Thickness(0, SlideDistance, 0, 0);
            _slideFull = new Vector(0, -SlideDistance);
        }
        if (tb.IsVertical)
            width += slide;
        else
            height += slide;

        // Twice on purpose: if the flyout was last on a screen with a different DPI, moving it
        // makes WPF rescale it to that screen's DPI and pick its own size. The second call
        // then sets the exact size, now that it's on the right screen.
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE);
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE);
    }

    /// <summary>Fades the flyout out, then hides it. The window itself stays, ready for next time.</summary>
    public void Dismiss()
    {
        if (!IsVisible || _closing)
            return;
        StartAnimation(closing: true);
    }

    private void FinishClosing()
    {
        Hide();
        Details.StopPulse();
        CancelPendingRow();
        foreach (FlyoutRow row in _rows)
        {
            row.Close(instantly: true);
            row.StopPulse();
        }
    }

    // ---- Opening and closing motion ----
    // Moved frame by frame for the display refresh each frame will be shown at (FrameClock),
    // as SmoothScroll and SmoothExpander do: WPF's own animations work out a position when
    // WPF ticks, not for when the frame is shown, which came out uneven when recorded.

    private void StartAnimation(bool closing)
    {
        _closing = closing;
        _fromOpacity = Panel.Opacity;
        _startMs = double.NaN;
        if (!_animating)
        {
            _useRefresh = FrameClock.AppliesTo(Panel);
            CompositionTarget.Rendering += OnFrame;
            _animating = true;
        }
        // The first step now, so the first frame drawn already shows it (a fade-out would
        // otherwise wait for WPF's slower idle pace to start).
        OnFrame(null, EventArgs.Empty);
    }

    private void StopAnimation()
    {
        if (!_animating)
            return;
        CompositionTarget.Rendering -= OnFrame;
        _animating = false;
    }

    // Called by WPF before it draws each frame.
    private void OnFrame(object? sender, EventArgs e)
    {
        double now = FrameClock.NextFrameMs(_useRefresh);
        if (double.IsNaN(_startMs))
            _startMs = now - FrameClock.PeriodMs;   // the first frame already shows some movement
        double elapsed = now - _startMs;

        if (_closing)
        {
            double t = Math.Clamp(elapsed / FadeOutMs, 0, 1);
            Panel.Opacity = _fromOpacity * (1 - t);
            if (t >= 1)
            {
                StopAnimation();
                _closing = false;
                FinishClosing();
            }
            return;
        }

        Panel.Opacity = _fromOpacity + (1 - _fromOpacity) * Math.Clamp(elapsed / FadeInMs, 0, 1);
        double p = SmoothExpander.KeySpline(0.1, 0.9, 0.2, 1, elapsed / SlideMs);
        _slide.X = _slideFrom.X * (1 - p);
        _slide.Y = _slideFrom.Y * (1 - p);
        if (elapsed >= Math.Max(SlideMs, FadeInMs))
            StopAnimation();
    }

    /// <summary>
    /// Redraws the panel: the first session in full at the top, the rest as rows below. Reuses
    /// the rows there are so hover and pulse don't restart. Resizes the window if open and the
    /// content's height changed. Needs at least one session.
    /// </summary>
    public void Update(IReadOnlyList<SessionState> sessions, DateTimeOffset now)
    {
        if (sessions.Count == 0)
            return;
        Details.Show(sessions[0], now);

        int others = sessions.Count - 1;
        Divider.Visibility = others > 0 ? Visibility.Visible : Visibility.Collapsed;
        while (_rows.Count > others)
        {
            FlyoutRow gone = _rows[^1];
            gone.Close(instantly: true);   // stops its opening/closing animation
            gone.StopPulse();              // and the amber flash, which runs forever otherwise
            if (_pendingRow == gone)
                CancelPendingRow();
            _rows.RemoveAt(_rows.Count - 1);
            Rows.Children.RemoveAt(Rows.Children.Count - 1);
        }
        while (_rows.Count < others)
        {
            FlyoutRow row = MakeRow();
            _rows.Add(row);
            Rows.Children.Add(row.Entry);
        }
        for (int i = 0; i < others; i++)
        {
            _rows[i].DividerAbove = i > 0;   // the first row has the divider under the top block
            _rows[i].Show(sessions[i + 1], now);
        }

        if (IsVisible && _tb is Taskbar.Info tb && MeasureHeight(tb) != _height)
            Place();
    }

    private FlyoutRow MakeRow()
    {
        var row = new FlyoutRow(FlyoutWidth - 2 * PanelInset);
        MakeClickable(row.Root, () => row.Session);
        // Resting on a row opens it after a moment (see RowOpenDelay); leaving it first doesn't.
        // An open row stays open while the mouse moves on to another row, and closes as that one
        // opens (closing first and opening 300 ms later made the panel shrink and grow again,
        // which looked jumpy). Leaving the rows altogether closes it at once. That can't make it
        // flicker: a row grows upwards from a fixed bottom edge, so as it closes its top edge
        // moves away from the pointer that left through it, and its bottom edge doesn't move.
        row.Root.MouseEnter += (_, _) =>
        {
            CancelPendingRow();
            if (row.IsOpen)
                return;
            _pendingRow = row;
            _rowTimer.Start();
        };
        row.Root.MouseLeave += (_, _) =>
        {
            if (_pendingRow == row)
                CancelPendingRow();
            // WPF raises the next row's MouseEnter right after this, so check once it has had
            // its turn (Input priority runs after the mouse events now being handled).
            Dispatcher.BeginInvoke(CloseRowsIfOffThem, DispatcherPriority.Input);
        };
        return row;
    }

    // The mouse isn't on any row (it moved to the top block, the top divider or off the panel):
    // close whichever is open.
    private void CloseRowsIfOffThem()
    {
        if (_rows.Any(r => r.Entry.IsMouseOver))   // a row, or the divider above one
            return;
        foreach (FlyoutRow row in _rows)
            row.Close();
    }

    private void CancelPendingRow()
    {
        _rowTimer.Stop();
        _pendingRow = null;
    }

    // Hover colour and click for the top block and each row. Transparent, not null: WPF only
    // sees the mouse over parts that are painted.
    // restingKey: the palette colour when the mouse isn't on it (the top block's raised shade);
    // none for the rows.
    private void MakeClickable(Border target, Func<SessionState?> session, string? restingKey = null)
    {
        void Rest()
        {
            if (restingKey == null)
                target.Background = Brushes.Transparent;
            else
                target.SetResourceReference(Border.BackgroundProperty, restingKey);
        }
        Rest();
        // The hover colour by name, from the light or dark palette (see Theme).
        target.MouseEnter += (_, _) => target.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
        target.MouseLeave += (_, _) => Rest();
        target.MouseLeftButtonUp += (_, e) =>
        {
            if (session() is SessionState s)
                SessionClicked?.Invoke(s);
            e.Handled = true;
        };
    }

    // ---- Win32 ----

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Taskbar.Rect rect);
}
