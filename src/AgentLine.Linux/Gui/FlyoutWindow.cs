using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace AgentLine;

/// <summary>
/// The hover panel (FlyoutWindow on Windows), opened from the panel widget or the tray icon: a
/// borderless window that stays on top, by the pointer (above it when the pointer is low on the
/// screen, below it when high) and kept on screen. At the top, the session the widget shows, in
/// full; below a divider, the other sessions as rows, in the widget's order. Resting the pointer
/// on a row for 300 ms opens it to the same details. Clicking the top block or a row brings that
/// session's window to the front, and the panel stays open. It closes on Esc and when it loses
/// focus; after a click it has handed the focus to the session's window itself, so then it
/// closes once the pointer has been away from it for a moment instead. A right-click anywhere in
/// it opens the app's menu, as a right-click on the Windows widget does.
/// </summary>
public sealed class FlyoutWindow : Window
{
    private const double FlyoutWidth = 360;
    private const double Gap = 8;
    private static readonly TimeSpan RowOpenDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan AwayBeforeClosing = TimeSpan.FromSeconds(1.5);

    private readonly Action<SessionState> _onClick;
    private readonly DispatcherTimer _rowTimer = new() { Interval = RowOpenDelay };
    private readonly DispatcherTimer _awayTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private string? _openRow;      // session id of the row opened by resting on it
    private string? _pendingRow;   // the row the pointer rests on, opening when the timer fires
    private bool _handedFocusAway; // a click gave the focus to a session's window
    private DateTimeOffset _awaySince = DateTimeOffset.MaxValue;
    private List<SessionState> _sessions = new();

    private bool _menuOpen;
    private int? _anchorBottom;   // in pixels, while the panel sits above the pointer
    private int _areaTop;

    public FlyoutWindow(Action<SessionState> onClick, Func<ContextMenu> menu)
    {
        _onClick = onClick;
        // Built afresh as it opens, so its ticks are current.
        ContextRequested += (_, e) =>
        {
            ContextMenu m = menu();
            m.Opened += (_, _) => _menuOpen = true;
            m.Closed += (_, _) =>
            {
                _menuOpen = false;
                Activate();
            };
            ContextMenu = m;
            m.Open(this);
            e.Handled = true;
        };
        Title = "AgentLine sessions";
        Width = FlyoutWidth;
        SizeToContent = SizeToContent.Height;
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        Topmost = true;
        ShowInTaskbar = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        _rowTimer.Tick += (_, _) =>
        {
            _rowTimer.Stop();
            _openRow = _overRows ? _pendingRow : null;
            Rebuild(DateTimeOffset.UtcNow);
        };
        _awayTimer.Tick += (_, _) => CheckPointerAway();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };
        Activated += (_, _) => _handedFocusAway = false;
        Deactivated += (_, _) =>
        {
            if (!_handedFocusAway && !_menuOpen)
                Close();
        };
        ClientSizeChanged();
        Closed += (_, _) =>
        {
            _rowTimer.Stop();
            _awayTimer.Stop();
        };
    }

    // Keeps the bottom edge in place when the height changes (see Place).
    private void ClientSizeChanged() => PropertyChanged += (_, e) =>
    {
        if (e.Property != ClientSizeProperty || _anchorBottom is not int bottom)
            return;
        int height = (int)Math.Ceiling(ClientSize.Height * RenderScaling);
        Position = new PixelPoint(Position.X, Math.Max(_areaTop, bottom - height));
    };

    /// <summary>Shows the sessions (in the widget's order); called again on every change and tick.</summary>
    public void Update(List<SessionState> sessions, DateTimeOffset now)
    {
        _sessions = sessions;
        if (sessions.Count == 0)
        {
            Close();   // the last session ended
            return;
        }
        Rebuild(now);
    }

    /// <summary>
    /// Opens by the pointer, on the screen it's on, and takes the focus: just off the edge of the
    /// panel it was opened from when that's known (dock), else just off the pointer.
    /// </summary>
    public void ShowNear((int X, int Y)? pointer, PanelRect? dock)
    {
        Rebuild(DateTimeOffset.UtcNow);
        Opacity = 0;   // placed first, then shown, so it doesn't appear in a corner
        Show();
        Dispatcher.UIThread.Post(() =>
        {
            Place(pointer, dock);
            Opacity = 1;
            Activate();
            // Window managers can refuse an app focusing its own new window; asking as a pager
            // does (source 2) is honoured, so Esc and clicking elsewhere work at once.
            if (TryGetPlatformHandle()?.Handle is IntPtr handle && handle != IntPtr.Zero)
                new X11Windows().Activate((ulong)handle);
        }, DispatcherPriority.Loaded);
    }

    private void Place((int X, int Y)? pointer, PanelRect? dock)
    {
        Screen? screen = pointer is { } p ? Screens.ScreenFromPoint(new PixelPoint(p.X, p.Y)) : null;
        screen ??= Screens.Primary;
        if (screen == null)
            return;
        PixelRect area = screen.WorkingArea;
        double scale = screen.Scaling;
        int width = (int)Math.Ceiling(Bounds.Width * scale);
        int height = (int)Math.Ceiling(Bounds.Height * scale);
        int gap = (int)(Gap * scale);
        (int x, int y) = pointer ?? (area.Right - width - gap, area.Bottom - height - gap);
        int left = Math.Clamp(x - width / 2, area.X + gap, Math.Max(area.X + gap, area.Right - width - gap));
        // Low on the screen (a bottom panel): above the pointer; high (a top panel): below it.
        bool above = y > area.Y + area.Height / 2;
        int top = above ? y - height - gap : y + gap;
        if (dock is { } d && d.Width >= d.Height)
        {
            // Off the panel's edge, not the pointer's: the working area doesn't always leave the
            // panel out (a panel that doesn't reserve its space), and the pointer may be anywhere
            // on the widget, so going by the pointer alone covered part of it (seen on Mint).
            above = d.Y + d.Height / 2 > area.Y + area.Height / 2;
            top = above ? d.Y - height - gap : d.Bottom + gap;
        }
        else if (dock is { } v)
        {
            // A panel down one side of the screen: beside it, level with the pointer.
            left = v.X + v.Width / 2 > area.X + area.Width / 2 ? v.X - width - gap : v.Right + gap;
            top = y - height / 2;
            above = false;
        }
        top = Math.Clamp(top, area.Y + gap, Math.Max(area.Y + gap, area.Bottom - height - gap));
        Position = new PixelPoint(left, top);
        // Above (a bottom panel), the panel grows upwards when a row opens, as on
        // Windows: its bottom edge stays put. Below it, it grows downwards.
        _anchorBottom = above ? top + height : null;
        _areaTop = area.Y + gap;
    }

    // The parts that stay for as long as the panel is open: the frame, the top block, and one
    // block per session row (by session id). Only what's inside them is drawn anew each second
    // (the times tick). Controls created under a pointer that doesn't move never hear it enter,
    // so rows made afresh every second could never open by resting on them (seen on X11).
    private Border? _frame;
    private Block? _top;
    private StackPanel? _rows;
    private readonly Dictionary<string, Block> _rowBlocks = new(StringComparer.Ordinal);
    private bool _overRows;

    // A block that shows the hover colour under the pointer and brings its session up on a click.
    private sealed class Block
    {
        public readonly Border Border = new() { CornerRadius = new CornerRadius(4), Cursor = new Cursor(StandardCursorType.Hand) };
        public SessionState? Session;
        public string? RestingKey;
        public bool Hovered;

        public void Paint(Palette palette) => Border.Background = Hovered
            ? Views.Brush(palette, "HoverBrush")
            : RestingKey != null ? Views.Brush(palette, RestingKey) : Brushes.Transparent;
    }

    private Block NewBlock(string? restingKey)
    {
        var block = new Block { RestingKey = restingKey };
        block.Border.PointerEntered += (_, _) => { block.Hovered = true; block.Paint(Palette.Current); };
        block.Border.PointerExited += (_, _) => { block.Hovered = false; block.Paint(Palette.Current); };
        block.Border.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || block.Session is not SessionState s)
                return;
            _handedFocusAway = true;
            _awaySince = DateTimeOffset.MaxValue;
            _awayTimer.Start();
            _onClick(s);
        };
        return block;
    }

    private void Rebuild(DateTimeOffset now)
    {
        if (_sessions.Count == 0)
            return;
        Palette palette = Palette.Current;

        if (_frame == null)
        {
            _top = NewBlock("RaisedBrush");
            _top.Border.Padding = new Thickness(8);
            _rows = new StackPanel();
            _rows.PointerEntered += (_, _) => _overRows = true;
            _rows.PointerExited += (_, _) =>
            {
                // Leaving the rows closes the open one, as on Windows.
                _overRows = false;
                _rowTimer.Stop();
                _pendingRow = null;
                if (_openRow != null)
                {
                    _openRow = null;
                    Rebuild(DateTimeOffset.UtcNow);
                }
            };
            var stack = new StackPanel();
            stack.Children.Add(_top.Border);
            stack.Children.Add(new Border { Height = 1, Margin = new Thickness(8, 4) });
            stack.Children.Add(_rows);
            _frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(4), Child = stack };
            Content = _frame;
        }
        _frame.Background = Views.Brush(palette, "BoxBrush");
        _frame.BorderBrush = Views.Brush(palette, "DividerBrush");
        var frameStack = (StackPanel)_frame.Child!;
        var topDivider = (Border)frameStack.Children[1];
        topDivider.Background = Views.Brush(palette, "DividerBrush");
        topDivider.IsVisible = _sessions.Count > 1;

        SessionState top = _sessions[0];
        _top!.Session = top;
        _top.Border.Child = Views.Details(palette, top, now);
        _top.Paint(palette);

        // The rows: kept by session id, in the widget's order, with dividers between them.
        var wanted = _sessions.Skip(1).ToList();
        foreach (string gone in _rowBlocks.Keys.Except(wanted.Select(s => s.SessionId)).ToList())
            _rowBlocks.Remove(gone);
        var children = new List<Control>();
        foreach (SessionState s in wanted)
        {
            if (!_rowBlocks.TryGetValue(s.SessionId, out Block? block))
            {
                block = NewBlock(null);
                string id = s.SessionId;
                block.Border.PointerEntered += (_, _) =>
                {
                    if (id == _openRow || (id == _pendingRow && _rowTimer.IsEnabled)) return;
                    _pendingRow = id;
                    _rowTimer.Stop();
                    _rowTimer.Start();
                };
                _rowBlocks[id] = block;
            }
            bool open = string.Equals(s.SessionId, _openRow, StringComparison.Ordinal);
            block.Session = s;
            block.Border.Child = open ? Views.Details(palette, s, now) : Views.Compact(palette, s, now);
            block.Border.Padding = open ? new Thickness(8) : new Thickness(8, 0);
            block.Border.Height = open ? double.NaN : 40;
            block.Paint(palette);
            if (children.Count > 0)
                children.Add(new Border { Height = 1, Margin = new Thickness(8, 4), Background = Views.Brush(palette, "DividerBrush") });
            children.Add(block.Border);
        }
        // The list only changes when the rows do, so the blocks under the pointer stay put.
        bool same = _rows!.Children.Count == children.Count
            && _rows.Children.Zip(children).All(p => ReferenceEquals(p.First, p.Second) || (p.First is Border a && p.Second is Border b
                && !_rowBlocks.Values.Any(x => x.Border == a || x.Border == b)));
        if (!same)
        {
            _rows.Children.Clear();
            _rows.Children.AddRange(children);
        }
        else
        {
            foreach (Control c in _rows.Children)
                if (c is Border d && !_rowBlocks.Values.Any(x => x.Border == d))
                    d.Background = Views.Brush(palette, "DividerBrush");
        }
    }

    // After a click: close once the pointer has been off the panel for AwayBeforeClosing.
    private void CheckPointerAway()
    {
        if (!_handedFocusAway)
        {
            _awayTimer.Stop();
            return;
        }
        var pointer = X11Windows.Pointer();
        var rect = new PixelRect(Position, PixelSize.FromSize(Bounds.Size, RenderScaling));
        bool inside = pointer is { } p && rect.Contains(new PixelPoint(p.X, p.Y));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (inside)
            _awaySince = DateTimeOffset.MaxValue;
        else if (_awaySince == DateTimeOffset.MaxValue)
            _awaySince = now;
        else if (now - _awaySince > AwayBeforeClosing)
            Close();
    }
}
