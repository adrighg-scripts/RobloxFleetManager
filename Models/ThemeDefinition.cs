namespace RobloxFleetManager.Models;

public sealed class ThemeDefinition
{
    public string Name { get; set; } = "Potassium Dark";
    public string Category { get; set; } = "Potassium";
    public bool IsLight { get; set; }

    // Core Surfaces
    public string WindowBg { get; set; } = "#0E0F13";
    public string SidebarBg { get; set; } = "#13151B";
    public string TopbarBg { get; set; } = "#13151B";
    public string PanelBg { get; set; } = "#171922";
    public string CardBg { get; set; } = "#1C1F2A";
    public string SurfaceAlt { get; set; } = "#232736";
    public string HoverBg { get; set; } = "#282D3E";

    // Borders
    public string Border { get; set; } = "#2A2E3D";
    public string BorderStrong { get; set; } = "#3C4257";

    // Accent & Primary Action
    public string Accent { get; set; } = "#7C5CFF";
    public string AccentHover { get; set; } = "#9075FF";
    public string AccentText { get; set; } = "#FFFFFF";

    // Text
    public string TextPrimary { get; set; } = "#ECEFF4";
    public string TextSecondary { get; set; } = "#B0B7C6";
    public string TextMuted { get; set; } = "#727B8E";

    // Semantic Status
    public string Success { get; set; } = "#34D399";
    public string Warning { get; set; } = "#FBBF24";
    public string Danger { get; set; } = "#F87171";
    public string CleanBadgeBg { get; set; } = "#13332B";
    public string CleanBadgeFg { get; set; } = "#5EEAD4";

    // Code Editor / Console
    public string EditorBg { get; set; } = "#0B0C10";
    public string EditorFg { get; set; } = "#E2E8F0";
}
