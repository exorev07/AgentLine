using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace AgentLine;

/// <summary>
/// The panel widget drawn as one picture, so the Generic Monitor plugin shows it as one button
/// (it gives text and a picture a button each). Drawn like the Windows widget (MainWindow.xaml,
/// SessionRow.xaml): a box with rounded corners (BoxBrush, BoxEdgeBrush), the logo in its state
/// colour on a tile at the left (TileBrush, 6 DIP each side of the 14 DIP logo), 8 DIP on, line 1
/// (the action, 12 DIP semibold, cut with an ellipsis) above line 2 (project | model on the
/// left, the time on the right, 11 DIP JetBrains Mono), then a divider and "+N" (11 DIP), and
/// 8 DIP of padding on the right. 220 to 270 DIP wide, growing in steps of 10 (MainWindow's
/// widths), one line on a low panel, the logo alone when the widget size is Logo only.
/// One DIP is one pixel on a panel of 32 to 48 pixels; a taller panel scales it up. On a
/// vertical panel it's drawn across the panel's width and turned to read from the top down.
/// The file is named after everything drawn in it, so a picture is drawn only when something
/// in it changes (the time, most often, once a second while working).
/// </summary>
public static class WidgetImage
{
    private const double MinWidth = 220, MaxWidth = 270, WidthStep = 10;
    private const double TilePadding = 6, LogoSize = 14, TextGap = 8, RightPadding = 8;
    private const double OthersGap = 10, OthersTextGap = 8, DividerHeight = 22;
    private const double MinProjectWidth = 48;

    public sealed record Content(
        string Agent, string LogoColour, bool LogoOnly,
        string Action, string ActionColour, string Project, string Model, string Time, string Others);

    /// <summary>Draws (or reuses) the widget's picture for this content; returns its path.</summary>
    public static string Png(Content c, Palette palette, PanelShape panel)
    {
        // The box fills the panel, less a pixel above and below; up to 40 DIP high at 1:1.
        // On a vertical panel it's drawn the same, across the panel's width, then turned.
        int height = Math.Max(16, panel.Size - 2);
        double s = height > 40 ? height / 40.0 : 1.0;
        string key = string.Join("\u0001", c.Agent, c.LogoColour, c.LogoOnly, c.Action, c.ActionColour, c.Project, c.Model,
            c.Time, c.Others, height, panel.Vertical, palette.IsDark, Settings.Current.ShowProject, Settings.Current.ShowModel);
        string hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
        string folder = Logos.CacheFolder();
        string file = Path.Combine(folder, $"widget-{hash}.png");
        if (File.Exists(file))
            return file;
        Directory.CreateDirectory(folder);

        using SKBitmap drawn = Draw(c, palette, height, s);
        using SKBitmap? turned = panel.Vertical ? Turned(drawn) : null;
        SKBitmap bitmap = turned ?? drawn;
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        string temp = file + "." + Environment.ProcessId + ".tmp";
        using (FileStream f = File.Create(temp))
            png.SaveTo(f);
        File.Move(temp, file, overwrite: true);
        RemoveOld(folder, file);
        return file;
    }

    // A quarter turn clockwise, so it reads from the top down with the logo at the top, the
    // way XFCE turns its own clock and labels on a vertical panel.
    private static SKBitmap Turned(SKBitmap drawn)
    {
        var turned = new SKBitmap(drawn.Height, drawn.Width, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(turned);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(drawn.Height, 0);
        canvas.RotateDegrees(90);
        canvas.DrawBitmap(drawn, 0, 0);
        return turned;
    }

    // Keeps the newest few pictures (the panel may still be loading the one before) and
    // deletes the rest.
    private static void RemoveOld(string folder, string keep)
    {
        try
        {
            foreach (FileInfo old in new DirectoryInfo(folder).GetFiles("widget-*.png")
                         .OrderByDescending(f => f.LastWriteTimeUtc).Skip(3))
            {
                if (old.FullName != keep)
                    old.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static SKBitmap Draw(Content c, Palette palette, int height, double s)
    {
        float S(double dip) => (float)(dip * s);
        using var line1Font = new SKFont(SansSemiBold, S(12));
        using var line2Font = new SKFont(Mono, S(11));
        using var othersFont = new SKFont(Sans, S(11));
        bool twoLines = height >= 28;
        double tile = TilePadding * 2 + LogoSize;

        // How wide: what the text needs, between the Windows widget's least and most, in steps.
        float width;
        if (c.LogoOnly)
        {
            width = height;
        }
        else
        {
            float othersWidth = c.Others.Length > 0 ? S(OthersGap) + S(1) + S(OthersTextGap) + othersFont.MeasureText(c.Others) : 0;
            float line2 = line2Font.MeasureText(LineTwoLeft(c.Project, c.Model)) + (c.Time.Length > 0 ? S(8) + line2Font.MeasureText(c.Time) : 0);
            float line1 = line1Font.MeasureText(c.Action) + (twoLines ? 0 : S(8) + line2Font.MeasureText(c.Time));
            double needed = (S(tile) + S(TextGap) + Math.Max(line1, twoLines ? line2 : 0) + othersWidth + S(RightPadding)) / s;
            double stepped = Math.Ceiling(needed / WidthStep) * WidthStep;
            width = S(Math.Clamp(stepped, MinWidth, MaxWidth));
        }

        var bitmap = new SKBitmap((int)Math.Ceiling(width), height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        float radius = S(4);
        var box = new SKRect(0, 0, bitmap.Width, height);
        using (var fill = Paint(palette.Hex("BoxBrush")))
            canvas.DrawRoundRect(box, radius, radius, fill);

        // The tile, rounded on the left like the box (no tile of its own when it's the logo alone).
        float tileWidth = c.LogoOnly ? bitmap.Width : S(tile);
        if (!c.LogoOnly)
        {
            using var tileFill = Paint(palette.Hex("TileBrush"));
            using var path = new SKPath();
            path.AddRoundRect(new SKRoundRect(new SKRect(0, 0, tileWidth, height), radius, radius));
            canvas.Save();
            canvas.ClipRect(new SKRect(0, 0, tileWidth, height));
            canvas.DrawPath(path, tileFill);
            canvas.Restore();
        }
        DrawLogo(canvas, c.Agent, c.LogoColour, tileWidth / 2, height / 2f, S(LogoSize));

        if (!c.LogoOnly)
        {
            float x = tileWidth + S(TextGap);
            float right = bitmap.Width - S(RightPadding);
            if (c.Others.Length > 0)
            {
                float textWidth = othersFont.MeasureText(c.Others);
                float textX = right - textWidth;
                float dividerX = textX - S(OthersTextGap) - S(1);
                float dividerHeight = Math.Min(S(DividerHeight), height - S(6));
                using (var divider = Paint(palette.Hex("DividerBrush")))
                    canvas.DrawRect(dividerX, (height - dividerHeight) / 2, S(1), dividerHeight, divider);
                DrawText(canvas, c.Others, textX, Middle(othersFont, height / 2f), othersFont, palette.Hex("SecondaryTextBrush"));
                right = dividerX - S(OthersGap);
            }
            float room = right - x;
            string secondary = palette.Hex("SecondaryTextBrush");

            if (twoLines)
            {
                // Both lines' boxes together, centred in the height.
                float h1 = line1Font.Spacing, h2 = line2Font.Spacing;
                float top = (height - (h1 + h2)) / 2;
                DrawText(canvas, Fit(c.Action, line1Font, room), x, top - line1Font.Metrics.Ascent, line1Font, c.ActionColour);
                float baseline2 = top + h1 - line2Font.Metrics.Ascent;
                float timeWidth = c.Time.Length > 0 ? line2Font.MeasureText(c.Time) : 0;
                if (c.Time.Length > 0)
                    DrawText(canvas, c.Time, right - timeWidth, baseline2, line2Font, secondary);
                float leftRoom = room - (c.Time.Length > 0 ? timeWidth + S(8) : 0);
                DrawLineTwoLeft(canvas, c.Project, c.Model, x, baseline2, leftRoom, line2Font, S(MinProjectWidth), palette);
            }
            else
            {
                // A low panel: one line, the action and the time on the right.
                float baseline = Middle(line1Font, height / 2f);
                float timeWidth = c.Time.Length > 0 ? line2Font.MeasureText(c.Time) : 0;
                if (c.Time.Length > 0)
                    DrawText(canvas, c.Time, right - timeWidth, baseline, line2Font, secondary);
                DrawText(canvas, Fit(c.Action, line1Font, room - (timeWidth > 0 ? timeWidth + S(8) : 0)), x, baseline, line1Font, c.ActionColour);
            }
        }

        string edge = palette.Hex("BoxEdgeBrush");
        if (!edge.EndsWith("00000000"))   // transparent on dark
        {
            using var stroke = Paint(edge);
            stroke.Style = SKPaintStyle.Stroke;
            stroke.StrokeWidth = 1;
            canvas.DrawRoundRect(new SKRect(0.5f, 0.5f, bitmap.Width - 0.5f, height - 0.5f), radius, radius, stroke);
        }
        return bitmap;
    }

    private static string LineTwoLeft(string project, string model) =>
        project.Length > 0 && model.Length > 0 ? project + " | " + model : project + model;

    // "project | model": the project is cut short first, down to MinProjectWidth; then the model goes.
    private static void DrawLineTwoLeft(SKCanvas canvas, string project, string model, float x, float baseline,
        float room, SKFont font, float minProject, Palette palette)
    {
        string secondary = palette.Hex("SecondaryTextBrush");
        string separator = palette.Hex("IdleBrush");
        float sepWidth = font.MeasureText(" | ");
        if (model.Length > 0 && project.Length > 0)
        {
            float modelWidth = font.MeasureText(model);
            float projectRoom = room - sepWidth - modelWidth;
            if (projectRoom >= Math.Min(minProject, font.MeasureText(project)))
            {
                string p = Fit(project, font, projectRoom);
                DrawText(canvas, p, x, baseline, font, secondary);
                float at = x + font.MeasureText(p);
                DrawText(canvas, " | ", at, baseline, font, separator);
                DrawText(canvas, model, at + sepWidth, baseline, font, secondary);
                return;
            }
            model = "";   // no room for both: the model goes
        }
        DrawText(canvas, Fit(project.Length > 0 ? project : model, font, room), x, baseline, font, secondary);
    }

    // The text, cut with an ellipsis to fit the room.
    private static string Fit(string text, SKFont font, float room)
    {
        if (room <= 0) return "";
        if (font.MeasureText(text) <= room) return text;
        int low = 0, high = text.Length;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (font.MeasureText(text[..mid].TrimEnd() + "\u2026") <= room) low = mid; else high = mid - 1;
        }
        return low == 0 ? "" : text[..low].TrimEnd() + "\u2026";
    }

    // The baseline that puts the font's letters in the middle of a line at y.
    private static float Middle(SKFont font, float y) => y - (font.Metrics.Ascent + font.Metrics.Descent) / 2;

    private static void DrawText(SKCanvas canvas, string text, float x, float baseline, SKFont font, string colour)
    {
        if (text.Length == 0) return;
        using var paint = Paint(colour);
        canvas.DrawText(text, x, baseline, SKTextAlign.Left, font, paint);
    }

    private static void DrawLogo(SKCanvas canvas, string agent, string colour, float cx, float cy, float size)
    {
        string data = Logos.PathData(agent);
        bool evenOdd = data.StartsWith("F0", StringComparison.Ordinal);
        if (data.StartsWith("F0", StringComparison.Ordinal) || data.StartsWith("F1", StringComparison.Ordinal))
            data = data[2..].TrimStart();
        using SKPath? path = SKPath.ParseSvgPathData(data);
        if (path == null) return;
        path.FillType = evenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding;
        SKRect b = path.Bounds;
        float scale = size / Math.Max(b.Width, b.Height);
        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.Scale(scale);
        canvas.Translate(-b.MidX, -b.MidY);
        using var paint = Paint(colour);
        canvas.DrawPath(path, paint);
        canvas.Restore();
    }

    private static SKPaint Paint(string hex) => new() { Color = SKColor.Parse(hex), IsAntialias = true, Style = SKPaintStyle.Fill };

    // The desktop's sans-serif (Segoe UI's place on Windows) and the built-in JetBrains Mono.
    private static readonly SKTypeface Sans = SKFontManager.Default.MatchFamily("sans-serif") ?? SKTypeface.Default;
    private static readonly SKTypeface SansSemiBold =
        SKFontManager.Default.MatchFamily("sans-serif", new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright))
        ?? Sans;
    private static readonly SKTypeface Mono = LoadMono();

    private static SKTypeface LoadMono()
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AgentLine.Fonts.JetBrainsMono-Regular.ttf");
        if (stream == null) return Sans;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        copy.Position = 0;
        return SKTypeface.FromStream(copy) ?? Sans;
    }
}
