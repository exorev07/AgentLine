using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AgentLine;

/// <summary>
/// Holds one entry of the hover panel (a row or a group's heading) and lets it come and go
/// smoothly: a new entry grows from nothing to its full height while it fades in, and one
/// that leaves shrinks away while it fades out, then raises Gone. The rows around it move
/// with it instead of jumping by a whole row in one frame.
///
/// It works by asking its parent for only part of its content's height (MeasureOverride)
/// and cutting off the rest (ClipToBounds); the content itself is laid out at full size,
/// top-aligned, so its text isn't squashed. Moved frame by frame on FrameClock with the same
/// decelerating curve as the rows opening (FlyoutRow).
///
/// It also glides an entry to a new place (Glide): when the panel's order changes, each entry
/// starts where it was drawn and slides to where it now belongs. A Border, not a plain
/// Decorator, so a row changing group can be painted with the panel's fill while it passes
/// over the others (their backgrounds are see-through, so the texts would mix otherwise).
/// </summary>
internal sealed class Reveal : Border
{
    private const double InMs = 250;
    private const double OutMs = 200;
    private const double GlideMs = 300;

    // The glide: an offset from the entry's place in the layout, moved back to 0.
    private readonly TranslateTransform _shift = new();
    private double _glideFrom;
    private double _glideStartMs = double.NaN;
    private bool _gliding;
    private bool _glideRefresh;

    private double _shown = 1;               // how much of the content shows, 0 to 1
    private double _from, _to = 1;
    private double _startMs = double.NaN;    // NaN until the first frame of a movement
    private double _durationMs;
    private bool _animating;
    private bool _useRefresh;

    /// <summary>Raised once a leaving entry has shrunk away (or was finished at once).</summary>
    public event Action? Gone;

    public Reveal(UIElement content)
    {
        Child = content;
        ClipToBounds = true;
        CornerRadius = new CornerRadius(4);   // as the rows (FlyoutRow), for the lifted fill
        RenderTransform = _shift;
    }

    /// <summary>How far it's drawn from its place in the layout right now, in DIPs.</summary>
    public double ShiftY => _shift.Y;

    /// <summary>
    /// Starts drawn `fromY` DIPs from its place in the layout and slides into it. lifted: drawn
    /// above the other entries, with the panel's fill behind it, while it slides (the row that
    /// changed group, passing over the rows between its old and new place).
    /// </summary>
    public void Glide(double fromY, bool lifted)
    {
        _glideFrom = fromY;
        _glideStartMs = double.NaN;
        if (lifted)
        {
            Panel.SetZIndex(this, 1);
            SetResourceReference(BackgroundProperty, "BoxBrush");
        }
        if (!_gliding)
        {
            _glideRefresh = FrameClock.AppliesTo(this);
            CompositionTarget.Rendering += OnGlideFrame;
            _gliding = true;
        }
        OnGlideFrame(null, EventArgs.Empty);
    }

    private void StopGlide()
    {
        _shift.Y = 0;
        Panel.SetZIndex(this, 0);
        ClearValue(BackgroundProperty);
        if (!_gliding)
            return;
        CompositionTarget.Rendering -= OnGlideFrame;
        _gliding = false;
    }

    private void OnGlideFrame(object? sender, EventArgs e)
    {
        double now = FrameClock.NextFrameMs(_glideRefresh);
        if (double.IsNaN(_glideStartMs))
            _glideStartMs = now - FrameClock.PeriodMs;   // the first frame already shows some movement
        double t = Math.Clamp((now - _glideStartMs) / GlideMs, 0, 1);
        _shift.Y = _glideFrom * (1 - SmoothExpander.KeySpline(0.1, 0.9, 0.2, 1, t));
        if (t >= 1)
            StopGlide();
    }

    /// <summary>Shrinking away, or gone.</summary>
    public bool IsLeaving => _to == 0;

    /// <summary>
    /// For the window's size: how much taller this entry still gets while growing in, or, while
    /// leaving, how much room it still takes that it will give back. In DIPs, as last measured.
    /// </summary>
    public double HeightToCome => IsLeaving
        ? -Full * _shown
        : Full * (1 - _shown) + (Inner?.HeightToCome ?? 0);

    /// <summary>
    /// A smaller Reveal inside this one's content (a row's divider, a heading's gap above it),
    /// counted in HeightToCome so the window is sized for it too before it moves.
    /// </summary>
    public Reveal? Inner { get; set; }

    /// <summary>
    /// Shows or hides it: smoothly from where it is, or at once (for a panel that isn't showing,
    /// or content that's growing in as a whole anyway). For a part of an entry, such as a divider,
    /// so its Gone, raised once hidden, means nothing here.
    /// </summary>
    public void Set(bool show, bool animate)
    {
        if (!animate)
        {
            if (show)
            {
                ShowNow();
                return;
            }
            Stop();
            IsHitTestVisible = false;
            _to = 0;
            Apply(0);
        }
        else if (show)
            GrowIn(fromNothing: false);
        else
            ShrinkAway();
    }

    private double Full => Child?.DesiredSize.Height ?? 0;

    /// <summary>Grows in: from nothing when it's new to the panel, otherwise from where it is.</summary>
    public void GrowIn(bool fromNothing)
    {
        IsHitTestVisible = true;
        if (fromNothing)
            Apply(0);
        if (_shown < 1)
            StartMoving(1, InMs);
        else
            _to = 1;
    }

    /// <summary>Shrinks away, then raises Gone. Not clickable meanwhile.</summary>
    public void ShrinkAway()
    {
        IsHitTestVisible = false;
        if (!IsLeaving)
            StartMoving(0, OutMs);
    }

    /// <summary>
    /// Shows fully at once, whatever it was doing (for a panel that isn't showing). Not Finish:
    /// a heading is reused, so one that shrank away last time would finish at height 0.
    /// </summary>
    public void ShowNow()
    {
        Stop();
        StopGlide();
        IsHitTestVisible = true;
        _to = 1;
        Apply(1);
    }

    /// <summary>Jumps to the end of its movement (for a panel that isn't showing).</summary>
    public void Finish()
    {
        Stop();
        StopGlide();
        Apply(_to);
        if (IsLeaving)
            Gone?.Invoke();
    }

    protected override Size MeasureOverride(Size available)
    {
        if (Child == null)
            return new Size(0, 0);
        Child.Measure(new Size(available.Width, double.PositiveInfinity));
        Size full = Child.DesiredSize;
        return new Size(full.Width, full.Height * _shown);
    }

    protected override Size ArrangeOverride(Size final)
    {
        // Full height, from the top; ClipToBounds cuts off what doesn't show yet.
        Child?.Arrange(new Rect(0, 0, final.Width, Child.DesiredSize.Height));
        return final;
    }

    private void StartMoving(double to, double durationMs)
    {
        _from = _shown;
        _to = to;
        _durationMs = durationMs;
        _startMs = double.NaN;
        if (!_animating)
        {
            _useRefresh = FrameClock.AppliesTo(this);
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

    // Called by WPF before it draws each frame, positioned for the refresh the frame will be
    // shown at (FrameClock), as FlyoutRow does.
    private void OnFrame(object? sender, EventArgs e)
    {
        double now = FrameClock.NextFrameMs(_useRefresh);
        if (double.IsNaN(_startMs))
            _startMs = now - FrameClock.PeriodMs;   // the first frame already shows some movement
        double t = Math.Clamp((now - _startMs) / _durationMs, 0, 1);
        double p = SmoothExpander.KeySpline(0.1, 0.9, 0.2, 1, t);
        Apply(_from + (_to - _from) * p);
        if (t >= 1)
        {
            Stop();
            if (IsLeaving)
                Gone?.Invoke();
        }
    }

    private void Apply(double shown)
    {
        _shown = shown;
        Opacity = shown;
        InvalidateMeasure();   // asks the panel for the new height
    }
}
