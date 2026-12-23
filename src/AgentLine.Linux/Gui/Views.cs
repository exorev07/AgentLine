using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AgentLine;

/// <summary>
/// One session drawn the way the Windows app draws it, built in code: the full details at the
/// top of the hover panel (SessionDetails.xaml) and the compact rows below it (SessionRow.xaml,
/// as FlyoutRow sizes it: 14 / 13 DIP, 40 DIP high). Same sizes, weights and margins. Every
/// colour comes from the palette by key; line 2's time is in JetBrains Mono (built in).
/// </summary>
public static class Views
{
    public static readonly FontFamily Mono = new("avares://agentline/Assets/Fonts#JetBrains Mono");

    public static IBrush Brush(Palette palette, string key) => new SolidColorBrush(Color.Parse(palette.Hex(key)));

    /// <summary>The agent's logo in the session's state colour.</summary>
    public static Control Logo(Palette palette, SessionState s, DisplayState state, double size = 14) => new Avalonia.Controls.Shapes.Path
    {
        Data = Geometry.Parse(Logos.PathData(s.Agent)),
        Width = size,
        Height = size,
        Stretch = Stretch.Uniform,
        Fill = Brush(palette, Display.StateBrushKey(state, s.Agent)),
    };

    /// <summary>
    /// The full view (SessionDetails): the action on up to two lines, "project | model" with the
    /// time, the folder, and the stats line.
    /// </summary>
    public static Control Details(Palette palette, SessionState s, DateTimeOffset now)
    {
        DisplayState state = s.GetDisplayState(now);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };

        Control logo = Logo(palette, s, state);
        logo.VerticalAlignment = VerticalAlignment.Top;
        logo.Margin = new Thickness(0, 2.5, 9, 0);   // level with the action's letters
        grid.Children.Add(logo);

        var action = new TextBlock
        {
            Text = s.ActionWithSummary(names: 3),
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            LineHeight = 19,
            Foreground = Brush(palette, state == DisplayState.NeedsYou ? "NeedsYouBrush" : "PrimaryTextBrush"),
        };
        Grid.SetColumn(action, 1);
        grid.Children.Add(action);

        Control line2 = LineTwo(palette, s, state, now, 13);
        line2.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetRow(line2, 1);
        Grid.SetColumn(line2, 1);
        grid.Children.Add(line2);

        string folder = Display.ShortFolder(s.Cwd);
        if (folder.Length > 0)
        {
            var folderText = new TextBlock
            {
                Text = MiddleCut(folder, 52),
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
                Foreground = Brush(palette, "SecondaryTextBrush"),
            };
            Grid.SetRow(folderText, 2);
            Grid.SetColumn(folderText, 1);
            grid.Children.Add(folderText);
        }

        string stats = Display.Stats(s, now);
        if (stats.Length > 0)
        {
            var statsText = new TextBlock
            {
                Text = stats,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brush(palette, "SecondaryTextBrush"),
            };
            Grid.SetRow(statsText, 3);
            Grid.SetColumn(statsText, 1);
            grid.Children.Add(statsText);
        }
        return grid;
    }

    /// <summary>A compact row (SessionRow at the hover panel's sizes): logo, action, line 2.</summary>
    public static Control Compact(Palette palette, SessionState s, DateTimeOffset now)
    {
        DisplayState state = s.GetDisplayState(now);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Control logo = Logo(palette, s, state);
        logo.VerticalAlignment = VerticalAlignment.Top;
        logo.Margin = new Thickness(0, 2.5, 9, 0);
        grid.Children.Add(logo);
        var action = new TextBlock
        {
            Text = s.ActionWithSummary(),
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brush(palette, state == DisplayState.NeedsYou ? "NeedsYouBrush" : "PrimaryTextBrush"),
        };
        Grid.SetColumn(action, 1);
        grid.Children.Add(action);
        Control line2 = LineTwo(palette, s, state, now, 13);
        Grid.SetRow(line2, 1);
        Grid.SetColumn(line2, 1);
        grid.Children.Add(line2);
        return grid;
    }

    // "project | model" on the left (only the project is cut short), the time on the right.
    private static Control LineTwo(Palette palette, SessionState s, DisplayState state, DateTimeOffset now, double size)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var left = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left, LastChildFill = true };
        string model = ModelName.Shorten(s.Model);
        if (model.Length > 0)
        {
            var modelPanel = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(modelPanel, Dock.Right);
            if (s.Project.Length > 0)
                modelPanel.Children.Add(new TextBlock { Text = "|", FontSize = size, Margin = new Thickness(5, 0), Foreground = Brush(palette, "IdleBrush") });
            modelPanel.Children.Add(new TextBlock { Text = model, FontSize = size, Foreground = Brush(palette, "SecondaryTextBrush") });
            left.Children.Add(modelPanel);
        }
        left.Children.Add(new TextBlock
        {
            Text = s.Project,
            FontSize = size,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brush(palette, "SecondaryTextBrush"),
        });
        grid.Children.Add(left);
        var time = new TextBlock
        {
            Text = Display.TimeFor(s, state, now),
            FontSize = size,
            FontFamily = Mono,
            Margin = new Thickness(8, 0, 0, 0),
            Foreground = Brush(palette, "SecondaryTextBrush"),
        };
        Grid.SetColumn(time, 1);
        grid.Children.Add(time);
        return grid;
    }

    // "~/code/\u2026/src/app": about two fifths from the start, the rest from the end.
    private static string MiddleCut(string text, int max)
    {
        if (text.Length <= max)
            return text;
        int keep = max - 1, head = keep * 2 / 5;
        return text[..head] + "\u2026" + text[^(keep - head)..];
    }
}
