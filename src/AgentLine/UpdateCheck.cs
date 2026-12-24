using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;

namespace AgentLine;

/// <summary>
/// Tells the user when a newer AgentLine is out: once a day, it asks GitHub for the latest
/// release of the repository (AppMenu.RepositoryUrl) and compares its version with this one.
/// A newer one gets one notification per version; clicking it opens the release page.
/// This is AgentLine's only network call. It sends a plain request (GitHub sees the IP address
/// and the AgentLine version in the User-Agent, nothing about the user or the sessions) and
/// never downloads or installs anything. Settings: "Check for updates" (on by default) and
/// "Check now" on the About card.
/// Offline, rate-limited, a private repository (GitHub answers 404) or any other problem: it
/// says nothing, writes nothing to error.log, and tries again an hour later.
/// </summary>
public sealed class UpdateCheck : IDisposable
{
    public enum Result { UpToDate, NewVersion, Failed }

    /// <summary>What a check found. Version and Url are set for NewVersion.</summary>
    public sealed record Outcome(Result Result, string? Version = null, string? Url = null);

    // The first check comes a few minutes after AgentLine starts, so it doesn't add to the
    // busy moments of a login. After that the timer wakes hourly and checks once the last
    // successful check is a day old (an hourly wake also copes with sleep and hibernation).
    private static readonly TimeSpan FirstCheckAfter = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan WakeEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);

    // When the last check succeeded and which version was last notified, in AgentLine's
    // folder (not settings.json, so exporting or resetting the settings doesn't touch it).
    private static readonly string StateFile = Path.Combine(ErrorLog.Folder, "update-check.json");

    // GitHub's API for the repository's newest release (drafts and pre-releases are left out
    // by GitHub). AGENTLINE_UPDATE_URL points it elsewhere, for testing against a local copy.
    private static readonly string? ApiUrl =
        Environment.GetEnvironmentVariable("AGENTLINE_UPDATE_URL") is { Length: > 0 } testUrl ? testUrl
        : AppMenu.RepositoryUrl.StartsWith("https://github.com/") ? "https://api.github.com/repos/" + AppMenu.RepositoryUrl["https://github.com/".Length..] + "/releases/latest"
        : null;   // a fork without its own page: no checks

    // One HttpClient for the app's lifetime (the documented way to use it). It follows the
    // Windows proxy settings. A release's JSON is a few KB; anything far bigger is refused.
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(20),
        MaxResponseContentBufferSize = 1024 * 1024,
    };

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    private readonly App _app;
    private readonly DispatcherTimer _timer = new() { Interval = FirstCheckAfter };
    private Task<Outcome>? _running;   // a check in progress, shared by anyone asking meanwhile

    public UpdateCheck(App app)
    {
        _app = app;
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = WakeEvery;
            if (!Settings.Current.CheckForUpdates || ApiUrl == null)
                return;
            State state = LoadState();
            if (state.LastChecked is DateTime last && DateTime.UtcNow - last < CheckEvery && DateTime.UtcNow >= last)
                return;
            await CheckAsync(notify: true);
        };
        _timer.Start();
    }

    /// <summary>The version this copy is, e.g. 1.5.0.</summary>
    public static string CurrentVersion => ErrorLog.Version;

    /// <summary>
    /// Asks GitHub now (also used by "Check now", which shows the result itself: notify false).
    /// Runs on the UI thread but waits off it; never throws.
    /// </summary>
    public Task<Outcome> CheckAsync(bool notify)
    {
        if (_running == null || _running.IsCompleted)
            _running = Run(notify);
        return _running;
    }

    private async Task<Outcome> Run(bool notify)
    {
        if (ApiUrl == null)
            return new Outcome(Result.Failed);
        // The request and the reading of the reply run on the thread pool; only the result
        // comes back here (the UI thread is shared with the taskbar, see AGENTS.md).
        Outcome outcome = await Task.Run(Fetch);
        if (outcome.Result == Result.Failed)
            return outcome;

        State state = LoadState();
        state.LastChecked = DateTime.UtcNow;
        if (outcome.Result == Result.NewVersion && IsNewer(outcome.Version, state.NotifiedVersion))
        {
            // Check now shows it on the card, so it counts as told; the daily check sends one
            // notification. No tray icon right now: not counted, the next check tries again.
            if (!notify || _app.Notify($"AgentLine {outcome.Version} is available",
                    $"You have {CurrentVersion}. Click to see what's new and download it.",
                    () => AppMenu.OpenInShell(outcome.Url!)))
                state.NotifiedVersion = outcome.Version;
        }
        SaveState(state);
        return outcome;
    }

    // The request itself. Any failure (offline, timeout, an error status, a reply that isn't
    // what's expected) is Failed, quietly.
    private static async Task<Outcome> Fetch()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ApiUrl);
            // GitHub's API refuses requests without a User-Agent.
            request.Headers.UserAgent.ParseAdd($"AgentLine/{CurrentVersion}");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using HttpResponseMessage response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                return new Outcome(Result.Failed);
            string text = await response.Content.ReadAsStringAsync();

            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("tag_name", out JsonElement tag) || tag.ValueKind != JsonValueKind.String
                || ParseVersion(tag.GetString()) is not Version latest)
                return new Outcome(Result.Failed);

            if (!IsNewer(latest.ToString(3), CurrentVersion))
                return new Outcome(Result.UpToDate);

            // The page to open is always the repository's own, never an address from the reply.
            return new Outcome(Result.NewVersion, latest.ToString(3), AppMenu.RepositoryUrl + "/releases/latest");
        }
        catch (Exception)
        {
            return new Outcome(Result.Failed);
        }
    }

    // "v1.5.0" or "1.5" -> 1.5.0 (three parts, as this app's version is written). Null if it
    // isn't a version.
    private static Version? ParseVersion(string? text)
    {
        text = text?.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(text, out Version? v))
            return null;
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
    }

    // True if version a is newer than b (b missing or unreadable counts as older).
    private static bool IsNewer(string? a, string? b)
    {
        Version? va = ParseVersion(a);
        Version? vb = ParseVersion(b);
        return va != null && (vb == null || va > vb);
    }

    // ---- The small file that remembers the last check ----

    private sealed class State
    {
        public DateTime? LastChecked { get; set; }      // UTC, last successful check
        public string? NotifiedVersion { get; set; }    // the newest version the user was told about
    }

    private static State LoadState()
    {
        try
        {
            if (File.Exists(StateFile))
                return JsonSerializer.Deserialize<State>(File.ReadAllText(StateFile), Json) ?? new State();
        }
        catch (Exception)
        {
            // Unreadable: start afresh (at worst one extra check or notification).
        }
        return new State();
    }

    private static void SaveState(State state)
    {
        try
        {
            Directory.CreateDirectory(ErrorLog.Folder);
            string temp = StateFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, Json));
            File.Move(temp, StateFile, overwrite: true);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("Remembering the update check", ex);   // only means it may check or notify again
        }
    }

    public void Dispose() => _timer.Stop();
}
