using System.Globalization;
using System.Text.RegularExpressions;

namespace AgentLine;

/// <summary>
/// Turns the model id the hook stores into a short label for the box,
/// e.g. "claude-opus-5-5" becomes "Opus 5.5", "gpt-6.3-astra" becomes "GPT-6.3 Astra" and
/// "gemini-helium-low" becomes "Gemini Helium".
/// </summary>
public static class ModelName
{
    // Current ids put the family first, then the version: claude-opus-5-5,
    // claude-sonnet-4-5-20250929, us.anthropic.claude-haiku-4-5-v1:0, claude-opus-5-5[1m].
    // Version parts are one or two digits; a longer number is a date and is skipped.
    private static readonly Regex FamilyFirst = new(
        @"(opus|sonnet|haiku|fable)-(\d{1,2})(?:[-.](\d{1,2}))?(?!\d)", RegexOptions.IgnoreCase);

    // Older ids put the version first: claude-3-5-sonnet-20241022.
    private static readonly Regex VersionFirst = new(
        @"claude-(\d{1,2})(?:-(\d{1,2}))?-(opus|sonnet|haiku)", RegexOptions.IgnoreCase);

    // Aliases without a version, such as "opus" or "sonnet[1m]".
    private static readonly Regex FamilyOnly = new(
        @"^(opus|sonnet|haiku|fable)", RegexOptions.IgnoreCase);

    // OpenAI's ids (Codex): "gpt-", a version, then words: gpt-6.3-astra, gpt-5-codex-mini, gpt-4o.
    private static readonly Regex Gpt = new(
        @"^gpt-(\d+(?:\.\d+)?[a-z]?)((?:-[a-z0-9]+)*)$", RegexOptions.IgnoreCase);

    // Google's ids (Antigravity): "gemini-", then words, the last one often the thinking level
    // (seen live: gemini-helium-low, gemini-4-hydrogen-medium; documented: gemini-3.6-flash-medium).
    private static readonly Regex Gemini = new(
        @"^gemini((?:-[a-z0-9.]+)+?)(?:-(?:minimal|low|medium|high|xhigh|max))?$", RegexOptions.IgnoreCase);

    /// <summary>Short label for a model id; "" when there is none.</summary>
    public static string Shorten(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return "";

        Match gpt = Gpt.Match(id.Trim());
        if (gpt.Success)
        {
            // "gpt-6.3-astra" -> "GPT-6.3 Astra": the version as OpenAI writes it, the words
            // after it capitalised, without the dashes.
            var words = gpt.Groups[2].Value.Split('-', StringSplitOptions.RemoveEmptyEntries)
                .Select(w => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w.ToLowerInvariant()));
            return string.Join(" ", new[] { "GPT-" + gpt.Groups[1].Value.ToLowerInvariant() }.Concat(words));
        }

        Match gemini = Gemini.Match(id.Trim());
        if (gemini.Success)
        {
            // "gemini-4-hydrogen-medium" -> "Gemini 4 Hydrogen": the words capitalised, without
            // the dashes, and without the thinking level, as the other agents' labels have none.
            var words = gemini.Groups[1].Value.Split('-', StringSplitOptions.RemoveEmptyEntries)
                .Select(w => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w.ToLowerInvariant()));
            return string.Join(" ", new[] { "Gemini" }.Concat(words));
        }

        Match m = FamilyFirst.Match(id);
        if (m.Success)
            return Label(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);

        m = VersionFirst.Match(id);
        if (m.Success)
            return Label(m.Groups[3].Value, m.Groups[1].Value, m.Groups[2].Value);

        m = FamilyOnly.Match(id);
        if (m.Success)
            return Label(m.Groups[1].Value, "", "");

        return id.Trim();   // something we don't recognise: show it as it is
    }

    // ("opus", "5", "5") -> "Opus 5.5"; ("opus", "4", "") -> "Opus 4"; ("opus", "", "") -> "Opus".
    private static string Label(string family, string major, string minor)
    {
        string name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(family.ToLowerInvariant());
        if (major.Length == 0)
            return name;
        return minor.Length > 0 ? $"{name} {major}.{minor}" : $"{name} {major}";
    }
}
