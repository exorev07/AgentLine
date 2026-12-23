using System.Reflection;
using System.Xml.Linq;
using SkiaSharp;

namespace AgentLine;

/// <summary>
/// The agents' logos as single-colour shapes, from the Windows app's own files
/// (src/AgentLine/Assets/ClaudeLogo.xaml and OpenAILogo.xaml, built into this app unchanged),
/// and as PNGs in a given colour for the panel widget, the tray icon and notifications, kept in
/// ~/.cache/AgentLine. The logos are trademarks of their owners (see README.md).
/// </summary>
public static class Logos
{
    /// <summary>The logo's path data (24 x 24 square), in WPF/Avalonia path markup.</summary>
    public static string PathData(string agent)
    {
        string key = Agents.LogoKey(agent);
        lock (Cache)
        {
            if (!Cache.TryGetValue(key, out string? data))
                Cache[key] = data = Read(key);
            return data;
        }
    }

    private static readonly Dictionary<string, string> Cache = new();

    private static string Read(string key)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"AgentLine.Assets.{key}.xaml")
            ?? throw new InvalidOperationException($"Assets/{key}.xaml is not built into the app.");
        return XDocument.Load(stream).Root!.Elements().First(e => e.Name.LocalName == "Geometry").Value.Trim();
    }

    /// <summary>
    /// A PNG of the logo in the colour ("#rrggbb"), size pixels square, centred with a little
    /// room round it; made once per agent, colour and size. Returns its path.
    /// </summary>
    public static string Png(string agent, string colour, int size)
    {
        string folder = CacheFolder();
        string file = Path.Combine(folder, $"logo-{Agents.LogoKey(agent)}-{colour.TrimStart('#')}-{size}.png");
        if (File.Exists(file))
            return file;
        Directory.CreateDirectory(folder);

        string data = PathData(agent);
        bool evenOdd = data.StartsWith("F0", StringComparison.Ordinal);
        if (data.StartsWith("F0", StringComparison.Ordinal) || data.StartsWith("F1", StringComparison.Ordinal))
            data = data[2..].TrimStart();
        using SKPath path = SKPath.ParseSvgPathData(data)
            ?? throw new InvalidDataException($"Can't read the {agent} logo's path data.");
        path.FillType = evenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding;

        using var bitmap = new SKBitmap(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            // Fit the shape's bounds in the square, 1/12 of it free on each side, centred.
            SKRect bounds = path.Bounds;
            float room = size * 10f / 12f;
            float scale = room / Math.Max(bounds.Width, bounds.Height);
            canvas.Translate(size / 2f, size / 2f);
            canvas.Scale(scale);
            canvas.Translate(-bounds.MidX, -bounds.MidY);
            using var paint = new SKPaint { Color = SKColor.Parse(colour), IsAntialias = true, Style = SKPaintStyle.Fill };
            canvas.DrawPath(path, paint);
        }
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        // Written under another name and renamed, so the panel never reads half a file.
        string temp = file + "." + Environment.ProcessId + ".tmp";
        using (FileStream f = File.Create(temp))
            png.SaveTo(f);
        File.Move(temp, file, overwrite: true);
        return file;
    }

    public static string CacheFolder()
    {
        string cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } c && c.StartsWith('/')
            ? c : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        return Path.Combine(cache, "AgentLine");
    }
}
