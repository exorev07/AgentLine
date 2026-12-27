using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace AgentLine;

/// <summary>
/// A session's agent logo, in the agent's own colours, with its state shown on the tile behind
/// it: plain while working, a soft amber flash while it needs you, a faint green tint once done
/// (until the user has looked at it, see DoneSeen).
/// A quiet session (no news for a long time) shows the logo's shape in grey on a plain tile.
///
/// On the widget the tile is the widget's own tile at its left edge (UseTileWash). In the hover
/// panel there is no tile, so the logo brings a small rounded square of its own, which is
/// see-through until there is a state to show.
///
/// It's a Grid holding the tint, the picture and the grey shape on top of one another; its
/// Width and Height are the logo's size.
/// </summary>
public sealed class AgentLogo : Grid
{
    // How far the logo's own rounded square reaches past the logo on each side (DIP).
    private const double WashReach = 4;

    private readonly Border _ownWash = new()
    {
        CornerRadius = new CornerRadius(4),
        Margin = new Thickness(-WashReach),   // larger than the logo: a negative margin draws past it
        IsHitTestVisible = false,
    };
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly Path _shape = new() { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };

    private Border _wash;          // the tint shown: our own, or the widget's tile (UseTileWash)
    private bool _flashing;
    private string? _agent;        // the agent last shown, for its LogoScale

    public AgentLogo()
    {
        _wash = _ownWash;
        // A picture scaled down from 96 pixels (Antigravity's) looks soft or jagged with WPF's
        // default scaling on some screens; HighQuality picks the best filter.
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _image.RenderTransformOrigin = _shape.RenderTransformOrigin = new Point(0.5, 0.5);
        Children.Add(_ownWash);
        Children.Add(_image);
        Children.Add(_shape);
        _shape.SetResourceReference(Shape.FillProperty, "IdleBrush");
    }

    /// <summary>
    /// Shows the state on <paramref name="tile"/> (a layer over the widget's tile, under the
    /// logo) instead of on the logo's own little square, which then stays hidden.
    /// </summary>
    public void UseTileWash(Border tile)
    {
        StopFlash();
        _ownWash.Visibility = Visibility.Collapsed;
        _wash = tile;
    }

    /// <summary>
    /// False while the logo can't be seen (the widget hidden): then "needs you" doesn't start
    /// the flash, which would keep WPF drawing frames for nothing.
    /// </summary>
    public bool FlashAllowed { get; set; } = true;

    /// <summary>Draws <paramref name="session"/>'s logo in <paramref name="state"/>.</summary>
    public void Show(SessionState session, DisplayState state)
    {
        string agent = session.Agent;
        bool quiet = state == DisplayState.Quiet;
        // SetResourceReference is DynamicResource in code: it follows the palette when the
        // theme changes.
        _image.SetResourceReference(Image.SourceProperty, Agents.ColourLogoKey(agent));
        _shape.SetResourceReference(Path.DataProperty, Agents.LogoShapeKey(agent));
        // Drawn larger round its middle where Agents.LogoScale says so. A RenderTransform only
        // changes the drawing, not the room it takes, so the layout stays the same.
        // Set only when the agent changes: Show runs every second.
        if (agent != _agent)
        {
            _agent = agent;
            double s = Agents.LogoScale(agent);
            _image.RenderTransform = _shape.RenderTransform = new ScaleTransform(s, s);
        }
        _image.Visibility = quiet ? Visibility.Collapsed : Visibility.Visible;
        _shape.Visibility = quiet ? Visibility.Visible : Visibility.Collapsed;

        string? tint = state switch
        {
            DisplayState.NeedsYou => "NeedsYouTileBrush",
            // Green only for a finished turn the user hasn't looked at yet (DoneSeen). A
            // session opened but never prompted ("Ready") is idle too, and is never green.
            DisplayState.Idle when DoneSeen.IsNew(session) => "DoneTileBrush",
            _ => null,
        };
        if (tint != null)
            _wash.SetResourceReference(Border.BackgroundProperty, tint);
        else
            _wash.Background = null;   // the tile's own colour shows through
        SetFlash(state == DisplayState.NeedsYou && FlashAllowed);
    }

    /// <summary>Stops the flash, e.g. when the widget or panel hides.</summary>
    public void StopFlash() => SetFlash(false);

    // Fades the amber in and out, about one beat a second, as the logo pulsed before the logos
    // were in colour. Not restarted on every redraw: that would make it jump.
    private void SetFlash(bool on)
    {
        if (on == _flashing)
            return;
        _flashing = on;
        if (on)
        {
            var fade = new DoubleAnimation(1.0, 0.0, TimeSpan.FromSeconds(0.9))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            // WPF draws an animation at the screen's refresh rate (165 Hz on some laptops), which
            // for this slow fade of a faint tint cost a fifth of a CPU core for as long as a
            // session waited. 30 frames a second looks the same: each step is under 1% of the tint.
            Timeline.SetDesiredFrameRate(fade, 30);
            _wash.BeginAnimation(OpacityProperty, fade);
        }
        else
        {
            _wash.BeginAnimation(OpacityProperty, null);   // null removes the animation
        }
    }
}
