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
/// </summary>
internal sealed class Reveal : Decorator
{
    private const double InMs = 250;
    private const double OutMs = 200;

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
    }

    /// <summary>Shrinking away, or gone.</summary>
    public bool IsLeaving => _to == 0;

    /// <summary>
    /// For the window's size: how much taller this entry still gets while growing in, or, while
    /// leaving, how much room it still takes that it will give back. In DIPs, as last measured.
    /// </summary>
    public double HeightToCome => IsLeaving ? -Full * _shown : Full * (1 - _shown);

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

    /// <summary>Jumps to the end of its movement (for a panel that isn't showing).</summary>
    public void Finish()
    {
        Stop();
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
