using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentLine;

/// <summary>
/// The hover panel: every open session as a compact row, grouped under small headings in the
/// order of what needs the user most: needs you, working, done (finished, not seen yet), idle.
/// Within a group the rows stay in the order the sessions started, so a row moves only when
/// its session changes group (as herdr keeps its list in a fixed order). Clicking a row brings
/// that session's window to the front; the panel stays open. Resting the mouse on a row opens
/// it to the full details (FlyoutRow), until the mouse leaves the rows. MainWindow decides
/// when the panel opens and closes.
/// </summary>
public partial class FlyoutWindow : Window
{
    // Sizes in DIPs, like the box.
    private const double FlyoutWidth = 360;
    private const double GapToTaskbar = 8;
    private const double PanelInset = 1 + 4;   // the panel's border and padding, each side

    // How long the mouse rests on a row before it opens. Passing over rows (on the way from the
    // widget to a row further up, say) opens nothing, so the panel doesn't jump about.
    private static readonly TimeSpan RowOpenDelay = TimeSpan.FromMilliseconds(300);
    private readonly DispatcherTimer _rowTimer = new() { Interval = RowOpenDelay };
    private FlyoutRow? _pendingRow;   // the row the mouse is resting on, until the delay is up
    private readonly List<FlyoutRow> _rows = new();   // in the order shown
    // Each session keeps its own row while it's open, wherever it moves, so an open row stays
    // open and the amber flash doesn't restart when the order changes.
    private readonly Dictionary<string, FlyoutRow> _rowsById = new();

    // The groups, in the order shown, and a heading for each (made once, shown when not empty).
    private enum Group { NeedsYou, Working, Done, Idle }
    private static readonly string[] GroupNames = { "Needs you", "Working", "Done", "Idle" };
    private readonly GroupHeading[] _headings;
    private readonly Dictionary<UIElement, Reveal> _reveals = new();   // see RevealOf
    private readonly Dictionary<string, Group> _groupOf = new();      // each session's group, as last shown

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

    /// <summary>Raised when a row is clicked, with its session.</summary>
    public event Action<SessionState>? SessionClicked;

    public FlyoutWindow()
    {
        InitializeComponent();
        // Create the native window now (still hidden), so it can be placed before it shows.
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        Panel.RenderTransform = _slide;
        _headings = GroupNames.Select(name => new GroupHeading(name)).ToArray();
        Closed += (_, _) =>
        {
            StopAnimation();
            _rowTimer.Stop();
        };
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
        CancelPendingRow();
        foreach (FlyoutRow row in _rows)
        {
            row.Root.Background = Brushes.Transparent;   // no hover left over from last time
            if (!wasOpen)
                row.Close(instantly: true);   // every row starts closed
        }
        // Fitted afresh while hidden; while it's still on screen (fading out), only ever grown.
        Place(fit: !wasOpen);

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
    /// closed, plus room for the tallest row to open into, with its action on two lines (it may
    /// wrap while open). So it stays the same while rows open, close and grow; only the panel
    /// inside changes (resizing a see-through window flickers). The extra room is see-through,
    /// and clicks pass through it.
    /// </summary>
    private int MeasureHeight(Taskbar.Info tb)
    {
        // Lay out what changed first (a row moving to a new height): Measure on its own returns
        // the panel's last size while a row below it has changed but the panel hasn't been
        // laid out since, and the row's height counted against that stale size put the window
        // a few pixels off, a resize every so often while a row moved.
        Panel.UpdateLayout();
        Thickness margin = Panel.Margin;
        Panel.Margin = new Thickness(0);   // the slide's room is added in Place
        Panel.Measure(new Size(FlyoutWidth, double.PositiveInfinity));
        Panel.Margin = margin;
        // Entries growing in or shrinking away are counted at the height they end up at, so
        // the window grows once, before a new row slides in, and not on every frame of it.
        double closed = Panel.DesiredSize.Height - _rows.Sum(r => r.ExtraHeight)
            + Rows.Children.Cast<Reveal>().Sum(r => r.HeightToCome);
        double roomToOpen = _rows.Count == 0 ? 0 : _rows.Max(r => r.TallestOpenHeight) - FlyoutRow.CollapsedHeight;
        return (int)Math.Ceiling((closed + roomToOpen) * tb.Scale);
    }

    /// <summary>
    /// Sizes and places the window for the panel's current content, next to the box it was
    /// opened from. fit: exactly the height needed, for a panel about to show. Otherwise (while
    /// it shows) the window only ever grows: resizing a see-through window shows its old picture
    /// at the new size for a frame before WPF draws the new one, which looked like a flicker
    /// when it happened on every update. A panel that needs less room just leaves more of the
    /// window see-through above it (it sits at the taskbar's edge), until the next open.
    /// </summary>
    private void Place(bool fit)
    {
        if (_tb is not Taskbar.Info tb)
            return;
        Taskbar.Rect box = _box;
        int width = (int)Math.Round(FlyoutWidth * tb.Scale);
        int height = MeasureHeight(tb);
        if (!fit && height <= _height)
            return;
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

        // Twice when fitting on purpose: if the flyout was last on a screen with a different
        // DPI, moving it makes WPF rescale it to that screen's DPI and pick its own size. The
        // second call then sets the exact size, now that it's on the right screen. Growing
        // while open stays on the same screen, so once is enough.
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE);
        if (fit)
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
    /// Redraws the panel: each group's heading, then its sessions as rows. Each session keeps
    /// its row, so hover and pulse don't restart; the panel's contents are put back in order
    /// only when the order really changed. Grows the window if open and the content needs more
    /// room. Needs at least one session.
    /// </summary>
    public void Update(IReadOnlyList<SessionState> sessions, DateTimeOffset now)
    {
        if (sessions.Count == 0)
            return;

        // Grouped, then in the order the sessions started, so rows don't trade places within a
        // group when one gets a new prompt. Sessions from an older hook without a start time
        // go first; the id breaks ties so the order is always the same.
        var grouped = sessions
            .Select(s => (Session: s, Group: GroupOf(s, now)))
            .OrderBy(x => x.Group)
            .ThenBy(x => x.Session.SessionStartedAt ?? DateTimeOffset.MinValue)
            .ThenBy(x => x.Session.SessionId, StringComparer.Ordinal)
            .ToList();

        // Rows for sessions that ended go.
        var open = grouped.Select(x => x.Session.SessionId).ToHashSet();
        foreach (string id in _rowsById.Keys.Where(id => !open.Contains(id)).ToList())
        {
            FlyoutRow gone = _rowsById[id];
            gone.Close(instantly: true);   // stops its opening/closing animation
            gone.StopPulse();              // and the amber flash, which runs forever otherwise
            if (_pendingRow == gone)
                CancelPendingRow();
            _rowsById.Remove(id);
            _groupOf.Remove(id);
        }

        // What the panel should hold, top to bottom: each group's heading, then its rows.
        var contents = new List<UIElement>();
        var changedGroup = new HashSet<UIElement>();   // rows whose session moved to another group
        _rows.Clear();
        Group? current = null;
        for (int i = 0; i < grouped.Count; i++)
        {
            (SessionState session, Group group) = grouped[i];
            if (group != current)
            {
                GroupHeading heading = _headings[(int)group];
                heading.Count = grouped.Count(x => x.Group == group);
                heading.SetFirst(current == null, AnimatesPart(heading.Element));
                RevealOf(heading.Element).Inner = heading.Gap;
                contents.Add(heading.Element);
            }
            if (!_rowsById.TryGetValue(session.SessionId, out FlyoutRow? row))
            {
                row = MakeRow();
                _rowsById[session.SessionId] = row;
            }
            if (_groupOf.TryGetValue(session.SessionId, out Group was) && was != group)
                changedGroup.Add(row.Entry);
            _groupOf[session.SessionId] = group;
            // A divider between rows of the same group.
            row.SetDividerAbove(group == current, AnimatesPart(row.Entry));
            RevealOf(row.Entry).Inner = row.Divider;
            row.Show(session, now);
            _rows.Add(row);
            contents.Add(row.Entry);
            current = group;
        }

        // Each entry sits in a Reveal, so while the panel shows, new rows and headings grow in
        // and ones that go shrink away where they were, instead of the rows around them jumping
        // by a whole row. While hidden, everything is put straight where it ends up.
        bool animate = IsVisible;
        var wanted = contents.Select(RevealOf).ToList();
        var old = Rows.Children.Cast<Reveal>().ToList();
        foreach (Reveal r in wanted)
        {
            if (!animate)
                r.ShowNow();
            else if (!old.Contains(r))
                r.GrowIn(fromNothing: true);
            else if (r.IsLeaving)
                r.GrowIn(fromNothing: false);   // came back while on its way out
        }
        // Entries no longer wanted keep their place, just after the entry that was above them,
        // until they've shrunk away (Gone takes them out).
        var order = new List<Reveal>(wanted);
        Reveal? above = null;
        foreach (Reveal r in old)
        {
            if (wanted.Contains(r))
            {
                above = r;
                continue;
            }
            if (!animate)
            {
                r.ShrinkAway();
                r.Finish();   // raises Gone now
                continue;
            }
            r.ShrinkAway();
            order.Insert(above == null ? 0 : order.IndexOf(above) + 1, r);
            above = r;
        }

        // Taking an element out and putting it back makes WPF lay it out and hover-test it again,
        // so only when something moved, came or went.
        if (!order.SequenceEqual(Rows.Children.Cast<Reveal>()))
        {
            // Where each entry is drawn now (its place in the layout plus any glide under way),
            // so after the reorder each can start from there and glide to its new place.
            // GetOffset is the place WPF laid it out at, without the glide's transform.
            var drawnAt = animate
                ? old.ToDictionary(r => r, r => VisualTreeHelper.GetOffset(r).Y + r.ShiftY)
                : null;
            Rows.Children.Clear();
            foreach (Reveal r in order)
                Rows.Children.Add(r);
            if (drawnAt != null)
            {
                Rows.UpdateLayout();   // the new places
                foreach (Reveal r in order)
                {
                    if (!drawnAt.TryGetValue(r, out double y))
                        continue;   // new: it grows in where it is
                    double from = y - VisualTreeHelper.GetOffset(r).Y;
                    if (Math.Abs(from) > 0.5)
                        r.Glide(from, lifted: r.Child is UIElement c && changedGroup.Contains(c));
                }
            }
        }

        if (IsVisible)
            Place(fit: false);   // grows the window only if the panel needs more room now
    }

    // Whether a part of this entry (a divider, a heading's gap) should move smoothly when it
    // changes: only while the panel shows and the entry is already in it. A new entry grows in
    // as a whole, and a hidden panel is put straight where it ends up.
    private bool AnimatesPart(UIElement entry) =>
        IsVisible && _reveals.TryGetValue(entry, out Reveal? r) && Rows.Children.Contains(r);

    // Which group a session is shown in. Done = a finished turn the user hasn't seen yet: the
    // ones with the green tile (DoneSeen). A turn that has only just finished stays with the
    // working ones for the moment it takes to find out whether the user is looking at it, so
    // it moves once (to Done or Idle) rather than twice. Quiet sessions (no word for a long
    // time) and ones never prompted go with the idle ones.
    private static Group GroupOf(SessionState s, DateTimeOffset now) => s.GetDisplayState(now) switch
    {
        DisplayState.NeedsYou => Group.NeedsYou,
        DisplayState.Working => Group.Working,
        DisplayState.Idle when DoneSeen.IsPending(s) => Group.Working,
        DisplayState.Idle when DoneSeen.IsNew(s) => Group.Done,
        _ => Group.Idle,
    };

    // The Reveal holding a row's entry or a heading, made the first time it's shown. A heading
    // keeps its Reveal (its group can empty and fill again); a row's goes with it once gone,
    // as rows are never reused for another session.
    private Reveal RevealOf(UIElement element)
    {
        if (_reveals.TryGetValue(element, out Reveal? reveal))
            return reveal;
        reveal = new Reveal(element);
        bool isHeading = _headings.Any(h => h.Element == element);
        Reveal r = reveal;
        r.Gone += () =>
        {
            Rows.Children.Remove(r);
            if (!isHeading)
            {
                _reveals.Remove(element);
                r.Child = null;   // lets the row go
            }
        };
        _reveals[element] = reveal;
        return reveal;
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
            // Settings' "Show details on hover" off: rows stay compact (read each time, so
            // flipping it takes effect at once).
            if (row.IsOpen || !Settings.Current.ExpandRowsOnHover)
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

    // The mouse isn't on the rows any more (it left the panel, or is on its edge): close
    // whichever is open. A divider or a group's heading between two rows counts as on them, so
    // moving on to a row in the next group hands over as between neighbours.
    private void CloseRowsIfOffThem()
    {
        if (Rows.IsMouseOver)
            return;
        foreach (FlyoutRow row in _rows)
            row.Close();
    }

    private void CancelPendingRow()
    {
        _rowTimer.Stop();
        _pendingRow = null;
    }

    // Hover colour and click for each row. Transparent, not null: WPF only sees the mouse over
    // parts that are painted.
    private void MakeClickable(Border target, Func<SessionState?> session)
    {
        target.Background = Brushes.Transparent;
        // The hover colour by name, from the light or dark palette (see Theme).
        target.MouseEnter += (_, _) => target.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
        target.MouseLeave += (_, _) => target.Background = Brushes.Transparent;
        target.MouseLeftButtonUp += (_, e) =>
        {
            if (session() is SessionState s)
                SessionClicked?.Invoke(s);
            e.Handled = true;
        };
    }

    /// <summary>
    /// A group's heading above its rows, e.g. "Working  2": the name in the secondary grey and
    /// the count in the quieter one, small, lined up with the rows' logos.
    /// </summary>
    private sealed class GroupHeading
    {
        private readonly Run _count = new();

        /// <summary>What goes in the panel's list: the gap above (see SetFirst), then the text.</summary>
        public StackPanel Element { get; }

        /// <summary>The extra gap above every heading but the top one, in a Reveal so it can grow and shrink.</summary>
        public Reveal Gap { get; }

        public GroupHeading(string name)
        {
            var nameRun = new Run(name);
            nameRun.SetResourceReference(TextElement.ForegroundProperty, "SecondaryTextBrush");
            _count.SetResourceReference(TextElement.ForegroundProperty, "IdleBrush");
            var text = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 4, 8, 2) };
            text.Inlines.Add(nameRun);
            text.Inlines.Add(new Run("  "));
            text.Inlines.Add(_count);
            Gap = new Reveal(new Border { Height = 6 }) { CornerRadius = new CornerRadius(0) };
            Element = new StackPanel();
            Element.Children.Add(Gap);
            Element.Children.Add(text);
        }

        public int Count
        {
            set => _count.Text = value.ToString(CultureInfo.CurrentCulture);
        }

        /// <summary>
        /// The top heading sits close to the panel's edge (4 DIPs); the others leave a gap to the
        /// group above (10). animate: grow or shrink the difference, else at once.
        /// </summary>
        public void SetFirst(bool first, bool animate) => Gap.Set(!first, animate);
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
