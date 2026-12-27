using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AgentLine;

/// <summary>How much of a session the row shows.</summary>
public enum RowLayout
{
    TwoLines,   // action; project | model and time (the normal box, and every flyout row)
    OneLine,    // action and time (a small taskbar has room for one line only)
    LogoOnly,   // just the logo on its state's tile (no room for text)
}

/// <summary>
/// Draws one session: the agent's logo on its state's tile, the action, and "project | model" with
/// the elapsed time. The box and the flyout rows are both made of this.
/// </summary>
public partial class SessionRow : UserControl
{

    private RowLayout _layout = RowLayout.TwoLines;
    private bool _modelMayGo;   // the box: drop the model when the project would be cut too short
    private bool _modelCramped;   // ... and it is now (see FitModel)
    private bool _logoInTile;       // the box: the logo sits in a tile at the box's edge (MoveLogoInto)
    private bool _narrowSpaces;     // the box: line 2 is monospace, with its spaces drawn narrower
    private string _modelName = "";   // the shortened model name shown, "" when unknown
    private bool _briefTimes;       // the box: shorter time wording (see TimeFor)

    // A space drawn at this share of the font size. A monospace font's space is as wide as a
    // letter (0.6 em), which leaves big holes in "Opus 5.5" and "2m 04s"; at half size it is
    // about as wide as a normal font's space. A smaller run can't make the line taller.
    private const double SpaceScale = 0.5;

    // The logo's size on one line and in the flyout rows (as in the XAML).
    private const double SmallLogo = 14;
    // The logo's size in the box's tile on two lines, and alone in a square.
    private const double TileLogo = 20;

    // The least the project name keeps before the model is dropped to make room (about six
    // letters and the "..."). A longer name is cut down to this first: the model is worth more
    // than the end of a long folder name.
    private const double MinProjectWidth = 48;

    // Which parts the user wants (settings window, the box only; flyout rows show them all).
    private bool _showProject = true;
    private bool _showModel = true;
    private bool _showTime = true;

    /// <summary>The session shown, or null before the first Show.</summary>
    public SessionState? Session { get; private set; }

    public SessionRow()
    {
        InitializeComponent();
        AlignBaseline(TimeText, ProjectText);
    }

    /// <summary>
    /// Fills in the row for <paramref name="session"/>. Returns a key naming the session and
    /// its state, so the box can tell when what it shows has really changed.
    /// </summary>
    public string Show(SessionState session, DateTimeOffset now)
    {
        Session = session;
        DisplayState state = session.GetDisplayState(now);

        StateIcon.Show(session, state);   // the agent's own logo, the state on its tile
        ActionText.Text = session.ActionWithSummary();   // one line: one file name at most

        ProjectText.Text = session.Project;
        // Sessions started before the hook knew about models have none until /model or a restart.
        _modelName = ModelName.Shorten(session.Model);
        SetText(ModelText, _modelName);
        SetText(TimeText, TimeFor(session, state, now, _briefTimes));
        UpdateParts();
        if (_modelMayGo)
            InvalidateMeasure();   // the texts' widths changed: check again whether the model fits
        return $"{session.SessionId}|{state}";
    }

    /// <summary>
    /// Switches between two lines, one line and the logo alone. On one line the time moves up
    /// beside the action and the project and model are left out.
    /// </summary>
    public void SetLayout(RowLayout layout)
    {
        if (layout == _layout)
            return;
        _layout = layout;

        bool text = layout != RowLayout.LogoOnly;
        bool twoLines = layout == RowLayout.TwoLines;
        ActionText.Visibility = text ? Visibility.Visible : Visibility.Collapsed;

        // The logo alone sits in the middle of the box, with no gap for text after it.
        // (Before UpdateParts, whose SizeLogo resets it for a logo in the box's tile.)
        StateIcon.Margin = text ? new Thickness(0, 0, 9, 0) : new Thickness(0);
        Root.HorizontalAlignment = text ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        UpdateParts();

        // Grid.SetRow etc. move an element to another cell of the row's grid.
        Grid.SetColumnSpan(ActionText, twoLines ? 2 : 1);
        Grid.SetRow(TimeText, twoLines ? 1 : 0);
        AlignBaseline(TimeText, twoLines ? ProjectText : ActionText);
    }

    /// <summary>
    /// Makes WPF size the row again from the inside out, after it was hidden. While the row was
    /// collapsed (the widget showing its logo alone), its inner panel was measured with every
    /// text hidden and kept that empty size: when the texts came back, the change didn't reach
    /// the elements between the panel and the row, so the row stayed 0 tall and the widget
    /// showed no text until the next action. Marking each of them out of date fixes that.
    /// </summary>
    public void Remeasure()
    {
        for (DependencyObject? d = Root; d != null && d != this; d = VisualTreeHelper.GetParent(d))
            (d as UIElement)?.InvalidateMeasure();
        InvalidateMeasure();
    }

    /// <summary>
    /// Which of project, model and time to show (the user's choice for the box). Takes effect
    /// at once. With neither project nor model the box shows the action, with the time below
    /// it if that is on.
    /// </summary>
    public void SetParts(bool project, bool model, bool time)
    {
        _showProject = project;
        _showModel = model;
        _showTime = time;
        UpdateParts();
    }

    // Shows or hides line 2's parts and the time, from the layout, the user's choices, whether
    // there is a model to show and whether the box is short of room.
    private void UpdateParts()
    {
        static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        bool twoLines = _layout == RowLayout.TwoLines;
        bool model = _showModel && _modelName.Length > 0 && !_modelCramped;
        ProjectText.Visibility = Shown(_showProject);
        ModelPanel.Visibility = Shown(model);
        ModelSeparator.Visibility = Shown(_showProject);   // "project | model"; no "|" before a lone model
        DetailsPanel.Visibility = Shown(twoLines && (_showProject || model));
        TimeText.Visibility = Shown(_layout != RowLayout.LogoOnly && _showTime);
        SizeLogo();
    }

    /// <summary>
    /// Moves the logo out of the row into <paramref name="tile"/>, the box's tile at its left
    /// edge, and shows the state on <paramref name="tileWash"/>, a layer over the whole tile.
    /// The row still swaps and redraws it as before (it's the same element, in a new parent).
    /// The flyout rows keep the logo beside their text, on its own little square.
    /// </summary>
    public void MoveLogoInto(Decorator tile, Border tileWash)
    {
        Root.Children.Remove(StateIcon);   // an element can have only one parent
        tile.Child = StateIcon;
        StateIcon.UseTileWash(tileWash);
        _logoInTile = true;
        SizeLogo();
    }

    /// <summary>
    /// Sets all of line 2 (project, "|", model) in the time's monospace font, so the line reads
    /// as one piece. Used by the box and the hover panel's rows (and, by hand, their open details).
    /// </summary>
    public void MonospaceLineTwo()
    {
        MakeMonospace(TimeText, ProjectText, ModelSeparator, ModelText);
        _narrowSpaces = true;
    }

    /// <summary>
    /// Gives project, "|" and model the time's monospace font, a narrower margin round the "|"
    /// (it already sits in the middle of a letter-wide slot) and lines the time up again.
    /// </summary>
    internal static void MakeMonospace(TextBlock time, TextBlock project, TextBlock separator, TextBlock model)
    {
        foreach (TextBlock t in new[] { project, separator, model })
            t.FontFamily = time.FontFamily;
        separator.Margin = new Thickness(2, 0, 2, 0);
        AlignBaseline(time, project);   // same font now, so this lines them up exactly
    }

    /// <summary>
    /// Shorter time wording, for the box: "Now" and "12m ago" instead of "Just now" and
    /// "no update for 12m". The flyout keeps the full wording.
    /// </summary>
    public void BriefTimes() => _briefTimes = true;

    // Puts text in a TextBlock, with narrow spaces when this row's line 2 is monospace.
    private void SetText(TextBlock block, string text)
    {
        if (_narrowSpaces)
            SetNarrowSpaced(block, text);
        else
            block.Text = text;
    }

    /// <summary>
    /// Puts text in a monospace TextBlock with each space as its own smaller run (a TextBlock can
    /// hold several runs of text, each with its own size), so "Opus 5.5" isn't gappy. Also used
    /// by a hover panel row's open details (SessionDetails).
    /// </summary>
    internal static void SetNarrowSpaced(TextBlock block, string text)
    {
        // Rebuilding the runs makes WPF redraw the window even when the text is the same, and
        // this runs every second; the text set last is kept in Tag to skip that.
        if (block.Tag is string shown && shown == text)
            return;
        block.Tag = text;
        if (!text.Contains(' '))
        {
            block.Text = text;
            return;
        }
        block.Inlines.Clear();
        string[] words = text.Split(' ');
        for (int i = 0; i < words.Length; i++)
        {
            if (i > 0)
                block.Inlines.Add(new Run(" ") { FontSize = block.FontSize * SpaceScale });
            block.Inlines.Add(new Run(words[i]));
        }
    }

    // Sizes the logo while it sits in the box's tile: a little larger on two lines (the box
    // is taller), the usual size otherwise. Centred on the tile, with no gap of its own: the
    // box keeps the space between the tile and the text.
    private void SizeLogo()
    {
        if (!_logoInTile)
            return;   // a flyout row: its logo stays as the XAML or PutLogoByAction placed it
        // The logo alone keeps the tile's size, so it looks the same as in the full widget.
        StateIcon.Width = StateIcon.Height = _layout == RowLayout.OneLine ? SmallLogo : TileLogo;
        StateIcon.HorizontalAlignment = HorizontalAlignment.Center;
        StateIcon.VerticalAlignment = VerticalAlignment.Center;
        StateIcon.Margin = new Thickness(0);
    }

    // The logo's width as part of the row: nothing once it has moved into the box's tile.
    private double LogoWidth => _logoInTile ? 0 : NaturalWidth(StateIcon);

    /// <summary>
    /// Lets line 2 leave the model out when the row is too narrow for it: the project name is
    /// cut short first, down to <see cref="MinProjectWidth"/>, and only then the model goes.
    /// For the box, which narrows when the taskbar is crowded; the panel's rows have room.
    /// </summary>
    public void DropModelWhenCramped() => _modelMayGo = true;

    // WPF asks each element how big it wants to be (measure) before placing it (arrange).
    // Deciding here, with the width the box gives the row, means the model comes and goes
    // with the box's width and the text, without the box having to know the text's sizes.
    protected override Size MeasureOverride(Size constraint)
    {
        if (_modelMayGo)
            FitModel(constraint.Width);
        return base.MeasureOverride(constraint);
    }

    // Works out whether "project | model" fits with at least MinProjectWidth of the project
    // left; if not, leaves the model out. Widths as in LineTwoWidth: each part on its own,
    // as the model's panel measures as 0 wide while it's hidden.
    private void FitModel(double width)
    {
        bool cramped = false;
        if (_layout == RowLayout.TwoLines && _showProject && _showModel && _modelName.Length > 0
            && !double.IsInfinity(width))
        {
            double model = ModelPanel.Children.Cast<UIElement>().Sum(NaturalWidth);
            double room = width - LogoWidth - SteadyTimeWidth() - model;   // left for the project
            cramped = room < Math.Min(NaturalWidth(ProjectText), MinProjectWidth);
        }
        if (cramped != _modelCramped)
        {
            _modelCramped = cramped;
            UpdateParts();
        }
    }

    // The time's width for FitModel: at least that of "00m 00s", the longest it gets in a turn
    // of under ten hours ("59m 59s", "9h 59m", "12m ago" are all as wide in a monospace font).
    // With the time's real width, the model vanished on a cramped box the moment "59s" became
    // "1m 00s", and could come back when a new turn started at "1s".
    private double SteadyTimeWidth()
    {
        if (TimeText.Visibility != Visibility.Visible)
            return 0;
        // Never shown, only measured; same font, size and margin as the time, spaced the same way.
        var gauge = new TextBlock { FontFamily = TimeText.FontFamily, FontSize = TimeText.FontSize, Margin = TimeText.Margin };
        SetText(gauge, "00m 00s");
        return Math.Max(NaturalWidth(TimeText), NaturalWidth(gauge));
    }

    /// <summary>
    /// Text sizes in DIPs for the action and for line 2 (project, model, time): 12 and 11 on
    /// the widget (the defaults), larger in the hover panel's rows, where there's room.
    /// </summary>
    public void SetTextSizes(double action, double lineTwo)
    {
        ActionText.FontSize = action;
        foreach (TextBlock t in new[] { ProjectText, ModelSeparator, ModelText, TimeText })
            t.FontSize = lineTwo;
        // The time's baseline was matched for the old sizes; match it again.
        AlignBaseline(TimeText, _layout == RowLayout.TwoLines ? ProjectText : ActionText);
    }

    /// <summary>
    /// Lines the logo up with the action's line instead of centring it on both lines, as the
    /// open details (SessionDetails) do. Used by the panel's rows; the widget keeps it centred.
    /// </summary>
    public void PutLogoByAction()
    {
        Grid.SetRowSpan(StateIcon, 1);
        StateIcon.VerticalAlignment = VerticalAlignment.Top;
        PutLogoBy(StateIcon, ActionText);
    }

    /// <summary>
    /// Moves a top-aligned logo so its middle is level with the middle of
    /// <paramref name="text"/>'s capital letters. The middle of the whole line would sit too
    /// low: a line also holds room below the letters for descenders (g, p). The letters'
    /// height is measured from the font itself: the outline of an "H" laid out as the
    /// TextBlock lays out its first line (same font, size and line height). Both must start
    /// at the same top. The logo's shape fills its square, so its middle is the square's.
    /// </summary>
    internal static void PutLogoBy(FrameworkElement logo, TextBlock text)
    {
        var h = new FormattedText("H", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
            text.FontSize, Brushes.Black, 1.0);
        if (!double.IsNaN(text.LineHeight))
            h.LineHeight = text.LineHeight;
        Rect ink = h.BuildGeometry(new Point(0, 0)).Bounds;
        double top = (ink.Top + ink.Bottom) / 2 - logo.Height / 2;
        var m = logo.Margin;
        logo.Margin = new Thickness(m.Left, Math.Max(0, top), m.Right, m.Bottom);
    }

    /// <summary>Stops the needs-you flash, e.g. when the box hides.</summary>
    public void StopPulse() => StateIcon.StopFlash();

    /// <summary>Whether Show may start the needs-you flash (see AgentLogo.FlashAllowed).</summary>
    public bool FlashAllowed { set => StateIcon.FlashAllowed = value; }

    // ---- Shared with SessionDetails (a hover panel row's open details) ----

    /// <summary>
    /// The time text. Working: time since the prompt, ticking (as Claude Code's own timer).
    /// Needs you: how long it has been waiting for you; back to the turn's time once it
    /// carries on. (An older hook doesn't record the wait's start: then since the last update.)
    /// Quiet: how long nothing has happened, so it's clear the line may be out of date.
    /// Idle: how long ago it finished.
    /// <paramref name="brief"/> (the box, short of room): "Now" for "Just now", and quiet
    /// as "12m ago" instead of "no update for 12m" (the grey logo already says it's quiet).
    /// </summary>
    internal static string TimeFor(SessionState session, DisplayState state, DateTimeOffset now,
        bool brief = false) => state switch
    {
        DisplayState.Working => FormatElapsed(now - (session.TurnStartedAt ?? now)),
        DisplayState.NeedsYou => FormatElapsed(now - (session.NeedsYouSince ?? session.UpdatedAt ?? now)),
        // Updated "in the future" (the clock was put back, or a damaged file; see GetDisplayState):
        // how long it has been can't be told.
        DisplayState.Quiet when session.SinceUpdate(now) < TimeSpan.Zero => "time unknown",
        DisplayState.Quiet => brief
            ? FormatRough(session.SinceUpdate(now)) + " ago"
            : "no update for " + FormatRough(session.SinceUpdate(now)),
        _ => session.SinceUpdate(now) < TimeSpan.FromMinutes(1)
            ? (brief ? "Now" : "Just now")
            : FormatRough(session.SinceUpdate(now)) + " ago",
    };

    /// <summary>
    /// How wide the icon and line 2 (project, model, time) would like to be with unlimited
    /// room. Line 1 doesn't count: the action changes on every tool call and is simply cut short.
    /// </summary>
    /// The model counts even while it's left out, so the box knows how wide it would need to be
    /// to show it again.
    public double LineTwoWidth()
    {
        // The model's parts are measured one by one: a collapsed panel measures as 0 wide.
        double model = _showModel && _modelName.Length > 0
            ? ModelPanel.Children.Cast<UIElement>().Sum(NaturalWidth)
            : 0;
        // The time counts as wide as FitModel counts it ("00m 00s" at least). Measured as shown,
        // a short time ("Now") left the box at a width where FitModel then dropped the model.
        return LogoWidth + NaturalWidth(ProjectText) + model + SteadyTimeWidth();
    }

    // How wide an element would like to be with unlimited room, margins included
    // (0 when it's collapsed). WPF measures it again with the real room when it lays out.
    public static double NaturalWidth(UIElement element)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return element.DesiredSize.Width;
    }

    /// <summary>
    /// Moves <paramref name="text"/> down (or up) so its baseline lines up with
    /// <paramref name="reference"/>'s. Needed when the two use different fonts: WPF places each
    /// TextBlock by its line box, and fonts put the baseline at different heights inside it
    /// (Segoe UI about 0.6 px lower than JetBrains Mono at 11 px). Both must be top-aligned
    /// and in the same grid row.
    /// </summary>
    internal static void AlignBaseline(TextBlock text, TextBlock reference)
    {
        static double Baseline(TextBlock t) => new FormattedText("0", CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch),
            t.FontSize, Brushes.Black, 1.0).Baseline;

        var m = text.Margin;
        text.Margin = new Thickness(m.Left, Baseline(reference) - Baseline(text), m.Right, m.Bottom);
    }

    // Exact, for a running turn: "45s", "2m 04s", "1h 05m". The second unit is padded to
    // two digits so the text keeps its length while it ticks.
    internal static string FormatElapsed(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h {t.Minutes:00}m";
        if (t.TotalMinutes >= 1) return $"{t.Minutes}m {t.Seconds:00}s";
        return $"{t.Seconds}s";
    }

    // Rough, for things in the past: "12m", "3h", "2d". Doesn't tick every second.
    internal static string FormatRough(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays}d";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours}h";
        return $"{Math.Max(1, (int)t.TotalMinutes)}m";
    }
}
