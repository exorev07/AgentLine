using System.IO;

namespace AgentLine;

/// <summary>
/// Writes unexpected errors to %LOCALAPPDATA%\AgentLine\error.log: the time, where it happened,
/// the error type, its message and the stack trace (the list of methods it went through).
/// Nothing from the sessions themselves is written. Past MaxSize the file is renamed to
/// error.old.log (replacing an older one) and a new one is started, so the two together stay
/// small. Uninstalling removes the whole folder.
/// </summary>
public static class ErrorLog
{
    private const long MaxSize = 100 * 1024;

#if AGENTLINE_LINUX
    // Linux: .NET gives "" for this folder (~/.local/share, or $XDG_DATA_HOME) while it doesn't
    // exist, as on a new account, which would make every path here relative. So no check.
    public static readonly string Folder = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify), "AgentLine");
#else
    public static readonly string Folder = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentLine");
#endif

    public static readonly string Path = System.IO.Path.Combine(Folder, "error.log");
    private static readonly string OldPath = System.IO.Path.Combine(Folder, "error.old.log");

    // Errors can come from several threads at once; one writes at a time.
    private static readonly object Lock = new();

    /// <summary>True if there is a log with something in it (the right-click menu then offers it).</summary>
    public static bool HasEntries
    {
        get
        {
            try
            {
                var file = new FileInfo(Path);
                return file.Exists && file.Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Adds an error to the log. Never throws: a failing log must not cause a new error.</summary>
    public static void Write(string where, Exception? error, string? note = null)
    {
        try
        {
            string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {where}  (AgentLine {Version})"
                + Environment.NewLine;
            if (note != null)
                text += note + Environment.NewLine;
            if (error != null)
                text += error + Environment.NewLine;   // type, message, stack trace, inner errors
            text = HideUserFolder(text) + Environment.NewLine;

            lock (Lock)
            {
                Directory.CreateDirectory(Folder);
                var file = new FileInfo(Path);
#if AGENTLINE_LINUX
                // Only the user can read the log (mode 600), like the session state. One from an
                // older version is closed here too, before it can become error.old.log. The
                // IsWindows checks are only for the compiler: these calls don't exist on Windows,
                // and it can't tell that the Linux build never runs there.
                const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                if (file.Exists && !OperatingSystem.IsWindows())
                    File.SetUnixFileMode(Path, ownerOnly);
#endif
                if (file.Exists && file.Length > MaxSize)
                    File.Move(Path, OldPath, overwrite: true);
#if AGENTLINE_LINUX
                // Makes the file when there is none, private from the start.
                if (!OperatingSystem.IsWindows())
                    new FileStream(Path, new FileStreamOptions
                    {
                        Mode = FileMode.OpenOrCreate,
                        Access = FileAccess.Write,
                        UnixCreateMode = ownerOnly,
                    }).Dispose();
#endif
                File.AppendAllText(Path, text);
            }
        }
        catch (Exception)
        {
            // Disk full, folder locked: nothing more can be done.
        }
    }

    /// <summary>The app's version, e.g. "1.0.0" (also shown at the top of the menu).</summary>
    public static string Version =>
        typeof(ErrorLog).Assembly.GetName().Version?.ToString(3) ?? "?";

    // Error messages can name files under the user's folder (e.g. the state folder), which
    // contains the Windows user name. Write "~" instead, so a log can be shared as it is.
    // (Build paths in stack traces are already hidden by PathMap in AgentLine.csproj.)
    private static string HideUserFolder(string text)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 3 ? text.Replace(home, "~", StringComparison.OrdinalIgnoreCase) : text;
    }
}
