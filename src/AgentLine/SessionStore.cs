using System.IO;
using System.Windows.Threading;

namespace AgentLine;

/// <summary>
/// Keeps every session file in the state folder loaded, and raises Changed when they change.
/// Lives on the UI thread: Changed is always raised there, so handlers can touch the window.
/// </summary>
public sealed class SessionStore : IDisposable
{
    // Retries after a file couldn't be read (e.g. caught mid-swap) before giving up until the next change.
    private const int MaxRetries = 3;

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounce;
    private Dictionary<string, SessionState> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private int _retries;

    public event Action? Changed;

    public IReadOnlyCollection<SessionState> Sessions => _sessions.Values;

    public SessionStore()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;

        // One hook event touches the folder several times (temp file, swap), so wait until
        // it has been quiet for a moment and then reload once.
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Reload();
        };
    }

    /// <summary>
    /// Starts watching if the folder exists, and reloads everything. Called at startup and
    /// then every few seconds as a backup: the watcher can miss events, and the folder may not
    /// exist yet (first run) or may be deleted and recreated (uninstall/reinstall).
    /// </summary>
    public void Poll()
    {
        EnsureWatcher();
        Reload();
    }

    private void EnsureWatcher()
    {
        bool exists = Directory.Exists(SessionState.FolderPath);
        if (_watcher != null && !exists)
            StopWatcher();
        if (_watcher != null || !exists)
            return;

        try
        {
            var w = new FileSystemWatcher(SessionState.FolderPath)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
            };
            // These events arrive on a background thread; hop over to the UI thread.
            w.Created += OnFolderEvent;
            w.Changed += OnFolderEvent;
            w.Deleted += OnFolderEvent;
            w.Renamed += OnFolderEvent;
            w.Error += (_, _) => _dispatcher.BeginInvoke(StopWatcher);   // the next Poll recreates it
            w.EnableRaisingEvents = true;
            _watcher = w;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Folder vanished in between, or can't be watched. The next Poll tries again.
        }
    }

    private void StopWatcher()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    private void OnFolderEvent(object sender, FileSystemEventArgs e) =>
        _dispatcher.BeginInvoke(() =>
        {
            _retries = 0;
            _debounce.Stop();
            _debounce.Start();
        });

    private void Reload()
    {
        var fresh = new Dictionary<string, SessionState>(StringComparer.OrdinalIgnoreCase);
        bool anyFailed = false;

        try
        {
            if (Directory.Exists(SessionState.FolderPath))
            {
                foreach (string file in Directory.EnumerateFiles(SessionState.FolderPath, "*.json"))
                {
                    SessionState? s = SessionState.TryLoad(file);
                    if (s != null && (s.IsDead() || s.IsAbandoned(DateTimeOffset.UtcNow)))
                    {
                        // Its agent has gone without SessionEnd (terminal closed, crash), or
                        // it was left behind a week ago with no process to check. Nothing
                        // will ever update the file again, so clear it away.
                        TryDelete(file);
                    }
                    else if (s != null)
                    {
                        fresh[file] = s;
                    }
                    else
                    {
                        // Keep the last good copy so the box doesn't blink to another session.
                        anyFailed = true;
                        if (_sessions.TryGetValue(file, out SessionState? old))
                            fresh[file] = old;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;   // folder deleted mid-listing; keep what we had, the next Poll sorts it out
        }

        _sessions = fresh;
        Changed?.Invoke();

        if (anyFailed && _retries < MaxRetries)
        {
            _retries++;
            _debounce.Start();
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Busy or locked: it's skipped anyway, and the next reload tries again.
        }
    }

    public void Dispose()
    {
        _debounce.Stop();
        StopWatcher();
    }
}
