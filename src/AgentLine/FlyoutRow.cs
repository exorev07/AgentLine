using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AgentLine;

/// <summary>
/// One of the hover panel's rows. Normally a compact SessionRow (40 DIP); when the mouse rests
/// on it, it opens to show the session's full details (SessionDetails), and closes again when the mouse leaves the rows (moving to another row
/// keeps it open until that one opens, then the two swap in one movement). The height
/// moves frame by frame on FrameClock, like the panel's own slide, while the compact and the
/// full view cross-fade. FlyoutWindow decides when a row opens.
/// </summary>
public sealed class FlyoutRow
{
    public const double CollapsedHeight = 40;
    private const double Padding = 8;      // left and right; the open details also get it top and bottom
    private const double OpenMs = 250;
    private const double CloseMs = 150;

    private readonly SessionRow _compact = new();
    private readonly SessionDetails _full = new();
    private readonly double _contentWidth;   // the width the details lay out in, for measuring them
    private double _from, _to;
    private double _openHeight = CollapsedHeight;   // as last measured
    private double _startMs = double.NaN;    // NaN until the first frame of a movement
    private double _durationMs;              // of the movement under way
    private bool _animating;
    private bool _useRefresh;

    /// <summary>The row itself: hover colour, clicks and the opening height apply to this.</summary>
    public Border Root { get; }

    /// <summary>
    /// What goes in the panel's list: a divider (see DividerAbove), then the row. The divider's
    /// strip counts as part of the row for hovering (FlyoutWindow checks Entry.IsMouseOver), so
    /// crossing it to the next row isn't "leaving the rows" and doesn't close the open one.
    /// </summary>
    public FrameworkElement Entry { get; }

    private readonly Reveal _divider;

    /// <summary>Open, or opening.</summary>
    public bool IsOpen { get; private set; }

    public SessionState? Session => _compact.Session;

    /// <param name="width">The row's width in DIPs (the panel's inner width).</param>
    public FlyoutRow(double width)
    {
        _contentWidth = width - 2 * Padding;
        // Both views sit in the same cell, top-aligned; the row's height and ClipToBounds decide
        // how much shows. The details stay laid out (just see-through) so they can be measured.
        _compact.Height = CollapsedHeight;
        _compact.MonospaceLineTwo();                       // line 2 as on the widget
        _compact.SetTextSizes(action: 14, lineTwo: 13);   // as the open details (SessionDetails)
        _compact.PutLogoByAction();                        // so does its logo
        _compact.VerticalAlignment = VerticalAlignment.Top;
        _full.VerticalAlignment = VerticalAlignment.Top;
        _full.Margin = new Thickness(0, Padding, 0, Padding);
        _full.Opacity = 0;
        var cell = new Grid();
        cell.Children.Add(_compact);
        cell.Children.Add(_full);

        Root = new Border
        {
            Child = cell,
            Height = CollapsedHeight,
            Padding = new Thickness(Padding, 0, Padding, 0),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
        };

        // Between two rows of the same group (FlyoutWindow puts a heading between groups).
        // In a Reveal of its own, so it grows in or shrinks away when the row above changes
        // instead of moving the row by its 9 DIPs in one frame.
        var line = new Border { Height = 1, Margin = new Thickness(8, 4, 8, 4) };
        line.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
        _divider = new Reveal(line) { CornerRadius = new CornerRadius(0) };
        var entry = new StackPanel { Background = Brushes.Transparent };   // painted, so it can be hovered
        entry.Children.Add(_divider);
        entry.Children.Add(Root);
        Entry = entry;
    }

    /// <summary>
    /// Whether a divider separates this row from the one above it (not for the first row of a
    /// group). animate: grow or shrink it (the row is already in the showing panel), else at once.
    /// </summary>
    public void SetDividerAbove(bool show, bool animate) => _divider.Set(show, animate);

    /// <summary>The divider's Reveal, for the window's size (Reveal.Inner).</summary>
    internal Reveal Divider => _divider;

    /// <summary>How much taller than a closed row it is right now (0 when closed).</summary>
    public double ExtraHeight => Root.Height - CollapsedHeight;

    /// <summary>How tall the row is when open, in DIPs.</summary>
    public double OpenHeight
    {
        get
        {
            _full.Measure(new Size(_contentWidth, double.PositiveInfinity));
            _openHeight = Math.Max(CollapsedHeight, _full.DesiredSize.Height);
            return _openHeight;
        }
    }

    public void Show(SessionState session, DateTimeOffset now)
    {
        // A different session in this place (the order changed): don't show it opened.
        if (IsOpen && _compact.Session?.SessionId != session.SessionId)
            Close(instantly: true);
        _compact.Show(session, now);
        _full.Show(session, now);
        // While open, a new height (the action wrapped onto its second line, or back onto one)
        // is moved to smoothly, at the speed of an opening, from wherever the row is now.
        // Snapping to each message's height made the panel's top edge jump with every message.
        // Costs little: a quarter of a second of frames, only when the line count changes.
        if (IsOpen)
        {
            double height = OpenHeight;
            if (Math.Abs(height - _to) > 0.5)
                StartMoving(height, OpenMs);
        }
    }

    /// <summary>
    /// The tallest the row can get when open with what its session shows now: its open height,
    /// plus the room the action still has to wrap onto a second line. FlyoutWindow makes room for
    /// this, so a row growing while open never needs the window to grow.
    /// </summary>
    public double TallestOpenHeight => OpenHeight + _full.ActionRoomLeft;

    public void Open() => Move(open: true, instantly: false, OpenMs);

    public void Close(bool instantly = false) => Move(open: false, instantly, CloseMs);

    /// <summary>
    /// Closes at the same speed and curve as a row opens, for handing over to the row that's
    /// opening now: as one shrinks the other grows, so the panel's height barely changes and
    /// the rows above don't bob down and up again.
    /// </summary>
    public void CloseAlongside() => Move(open: false, instantly: false, OpenMs);

    public void StopPulse()
    {
        _compact.StopPulse();
        _full.StopPulse();
    }

    private void Move(bool open, bool instantly, double durationMs)
    {
        if (open == IsOpen && !instantly)
            return;
        IsOpen = open;
        double to = open ? OpenHeight : CollapsedHeight;
        if (instantly)
        {
            Stop();
            _to = to;
            SetHeight(_to);
            return;
        }
        StartMoving(to, durationMs);
    }

    // Moves the height from where it is now to `to`, frame by frame.
    private void StartMoving(double to, double durationMs)
    {
        _durationMs = durationMs;
        _from = Root.Height;
        _to = to;
        _startMs = double.NaN;
        if (!_animating)
        {
            _useRefresh = FrameClock.AppliesTo(Root);
            CompositionTarget.Rendering += OnFrame;
            _animating = true;
        }
        OnFrame(null, EventArgs.Empty);   // the first step now, so the first frame drawn shows it
    }

    private void Stop()
    {
        if (!_animating)
            return;
        CompositionTarget.Rendering -= OnFrame;
        _animating = false;
    }

    // Called by WPF before it draws each frame. Position for the refresh the frame will be shown
    // at (FrameClock), as the panel's slide and the settings cards do.
    private void OnFrame(object? sender, EventArgs e)
    {
        double now = FrameClock.NextFrameMs(_useRefresh);
        if (double.IsNaN(_startMs))
            _startMs = now - FrameClock.PeriodMs;   // the first frame already shows some movement
        double t = Math.Clamp((now - _startMs) / _durationMs, 0, 1);
        // Decelerating, like the panel's slide (WinUI's popup curve).
        double p = SmoothExpander.KeySpline(0.1, 0.9, 0.2, 1, t);
        SetHeight(_from + (_to - _from) * p);
        if (t >= 1)
            Stop();
    }

    // Sets the height and cross-fades the two views by how far open the row is.
    private void SetHeight(double height)
    {
        Root.Height = height;
        double open = _openHeight - CollapsedHeight;   // measured by Move or Show just before
        double f = open > 0 ? Math.Clamp((height - CollapsedHeight) / open, 0, 1) : 0;
        _full.Opacity = f;
        _compact.Opacity = 1 - f;
    }
}
