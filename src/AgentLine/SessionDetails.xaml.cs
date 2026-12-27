using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AgentLine;

/// <summary>
/// One session in full (see SessionDetails.xaml), shown when a hover panel row opens
/// (FlyoutRow). The widget and the closed rows cut the action short; this shows all of it, plus the folder and a stats
/// line such as "12 Tool calls · 3 Files edited · Accept edits · Open 1h 05m". Parts a state
/// file doesn't have (older hook, nothing done yet) are left out.
/// </summary>
public partial class SessionDetails : UserControl
{
    private string _folder = "";   // the whole folder text, before it's cut to fit

    // The user's own folder, shown as "~" (shorter, and the same on every machine).
    private static readonly string Home =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');

    /// <summary>The session shown, or null before the first Show.</summary>
    public SessionState? Session { get; private set; }

    public SessionDetails()
    {
        InitializeComponent();
        // Line 2 in the time's monospace font, as on the widget and the rows (lines the time up too).
        SessionRow.MakeMonospace(TimeText, ProjectText, ModelSeparator, ModelText);
        SessionRow.PutLogoBy(StateIcon, ActionText);
        // The folder is cut to the width it gets, which is known only once laid out.
        Root.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged)
                FitFolder();
        };
    }

    public void Show(SessionState session, DateTimeOffset now)
    {
        Session = session;
        DisplayState state = session.GetDisplayState(now);

        StateIcon.Show(session, state);   // the agent's own logo, the state on its tile
        ActionText.Text = session.ActionWithSummary(names: 3);   // wraps over up to 2 lines

        ProjectText.Text = session.Project;
        string model = ModelName.Shorten(session.Model);
        SessionRow.SetNarrowSpaced(ModelText, model);
        ModelPanel.Visibility = model.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ModelSeparator.Visibility = session.Project.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionRow.SetNarrowSpaced(TimeText, SessionRow.TimeFor(session, state, now));

        string folder = ShortFolder(session.Cwd);
        FolderText.Visibility = folder.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (folder != _folder)
        {
            _folder = folder;
            FitFolder();
        }

        string stats = Stats(session, now);
        StatsText.Text = stats;
        StatsText.Visibility = stats.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// How much taller the action could still get, in DIPs, as last measured: it wraps onto at
    /// most two lines (MaxHeight), so a one-line action has one line's room left.
    /// </summary>
    public double ActionRoomLeft => Math.Max(0, ActionText.MaxHeight - ActionText.DesiredSize.Height);

    /// <summary>Stops the needs-you flash, e.g. when the panel closes.</summary>
    public void StopPulse() => StateIcon.StopFlash();

    // "12 Tool calls · 3 Files edited · Accept edits · Open 1h 05m", each part only when known.
    // The counts are for the current turn (or the last one, once it's done); a turn with no
    // tool calls leaves them out rather than saying "0".
    private static string Stats(SessionState s, DateTimeOffset now)
    {
        var parts = new List<string>();
        if (s.TurnToolCalls is int calls and > 0)
            parts.Add(calls == 1 ? "1 Tool call" : $"{calls} Tool calls");
        if (s.TurnFiles is { Count: > 0 } files)
            parts.Add(files.Count == 1 ? "1 File edited" : $"{files.Count} Files edited");
        if (!string.IsNullOrEmpty(s.Mode))
            parts.Add(s.Mode);
        if (s.SessionStartedAt is DateTimeOffset started)
            parts.Add("Open " + SessionRow.FormatElapsed(now - started));
        return string.Join(" · ", parts);
    }

    // The folder with the user's own folder as "~": C:\Users\me\code\app -> ~\code\app.
    private static string ShortFolder(string cwd)
    {
        if (cwd.Length == 0)
            return "";
        if (Home.Length > 0 && cwd.StartsWith(Home, StringComparison.OrdinalIgnoreCase)
            && (cwd.Length == Home.Length || cwd[Home.Length] is '\\' or '/'))
            return "~" + cwd[Home.Length..];
        return cwd;
    }

    /// <summary>
    /// Shows the folder, cut in the middle if it doesn't fit: "~\code\…\src\app". WPF only cuts
    /// text at the end, so this measures the text itself (FormattedText) and keeps as many
    /// characters as fit, about two fifths from the start and the rest from the end, where the
    /// project's own folders are.
    /// </summary>
    private void FitFolder()
    {
        // The column's width, not the TextBlock's: a TextBlock too long for its column is
        // laid out at its full width and clipped, so its own width says nothing about the room.
        double room = TextColumn.ActualWidth;
        if (room <= 0 || Fits(_folder, room))
        {
            FolderText.Text = _folder;   // not laid out yet (SizeChanged calls again), or it fits
            return;
        }
        // Binary search for the most characters that fit with "…" between them.
        int low = 0, high = _folder.Length - 1;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (Fits(MiddleCut(_folder, mid), room))
                low = mid;
            else
                high = mid - 1;
        }
        FolderText.Text = MiddleCut(_folder, low);
    }

    private static string MiddleCut(string text, int keep)
    {
        int head = keep * 2 / 5;
        return text[..head] + "\u2026" + text[^(keep - head)..];
    }

    private bool Fits(string text, double room)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FolderText.FontFamily, FolderText.FontStyle, FolderText.FontWeight, FolderText.FontStretch),
            FolderText.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace <= room;
    }
}
