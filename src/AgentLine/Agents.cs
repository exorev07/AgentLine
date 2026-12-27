namespace AgentLine;

/// <summary>
/// The coding agents AgentLine knows, by the name their hook writes in the state file's
/// "agent" field (hooks/README.md). Everything the app shows differently per agent lives here:
/// its name for people, its logo and (Linux) its working colour. A file with an unknown agent shows as Claude Code's, the
/// only agent before the field existed.
/// </summary>
public static class Agents
{
    public const string ClaudeCode = "claude-code";
    public const string Codex = "codex";
    public const string Antigravity = "antigravity";

    /// <summary>The agent's name in notifications, e.g. "Codex".</summary>
    public static string DisplayName(string agent) => agent switch
    {
        Codex => "Codex",
        Antigravity => "Antigravity",
        _ => "Claude Code",
    };

    /// <summary>
    /// The resource key of the agent's logo in its own colours (an ImageSource in Assets/,
    /// merged in App.xaml), as the Windows widget and hover panel draw it. The state shows on
    /// the tile behind it (AgentLogo.cs). Every logo fills the same 24 x 24 frame.
    /// </summary>
    public static string ColourLogoKey(string agent) => agent switch
    {
        Codex => "CodexLogo",
        Antigravity => "AntigravityColourLogo",
        _ => "ClaudeCodeLogo",
    };

    /// <summary>
    /// How much larger than its square the logo is drawn. Each logo fills the square by its own
    /// outline, so Claude Code's wide, flat mascot would look smaller than the others; drawn a
    /// fifth larger, it weighs about the same.
    /// </summary>
    public static double LogoScale(string agent) => agent switch
    {
        Codex or Antigravity => 1.0,
        _ => 1.2,
    };

    /// <summary>
    /// The resource key of the same logo as a single-colour shape (a Geometry in Assets/), which
    /// the Windows app draws grey while a session is quiet.
    /// </summary>
    public static string LogoShapeKey(string agent) => agent switch
    {
        Codex => "CodexLogoShape",
        Antigravity => "AntigravityLogo",
        _ => "ClaudeCodeLogoShape",
    };

    /// <summary>
    /// The Linux app's logo: the resource key of a Geometry in Assets/ (ClaudeLogo.xaml,
    /// OpenAILogo.xaml, AntigravityLogo.xaml), tinted with the state colour.
    /// </summary>
    public static string LogoKey(string agent) => agent switch
    {
        Codex => "OpenAILogo",
        Antigravity => "AntigravityLogo",
        _ => "ClaudeLogo",
    };

    /// <summary>
    /// The Linux app's palette key of the logo's colour while the agent is working: each agent
    /// in its own product's colour. Needs you (amber) and done (grey) are the same for all.
    /// </summary>
    public static string WorkingBrushKey(string agent) => agent switch
    {
        Codex => "CodexWorkingBrush",
        Antigravity => "AntigravityWorkingBrush",
        _ => "ClaudeCodeWorkingBrush",
    };
}
