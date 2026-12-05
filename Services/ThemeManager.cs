using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using RobloxFleetManager.Models;

namespace RobloxFleetManager.Services;

public sealed class ThemeManager
{
    private readonly ConfigStore _configStore;
    public IReadOnlyList<ThemeDefinition> BuiltInThemes { get; }
    public List<ThemeDefinition> AllThemes { get; private set; } = new();
    public ThemeDefinition CurrentTheme { get; private set; }

    public event Action<ThemeDefinition>? ThemeChanged;

    public ThemeManager(ConfigStore configStore)
    {
        _configStore = configStore;
        BuiltInThemes = CreateBuiltInThemes();
        CurrentTheme = BuiltInThemes[0];
        ReloadThemes();
    }

    public void ReloadThemes()
    {
        var list = new List<ThemeDefinition>(BuiltInThemes);
        if (Directory.Exists(ConfigStore.ThemesDir))
        {
            foreach (string file in Directory.GetFiles(ConfigStore.ThemesDir, "*.json"))
            {
                try
                {
                    var custom = ParseThemeJson(file);
                    if (custom != null)
                    {
                        custom.Category = "Custom JSON";
                        list.Add(custom);
                    }
                }
                catch { }
            }
        }
        AllThemes = list;
    }

    public bool ApplyTheme(string themeName)
    {
        var found = AllThemes.FirstOrDefault(t => t.Name.Equals(themeName, StringComparison.OrdinalIgnoreCase))
                    ?? AllThemes.First();

        CurrentTheme = found;
        _configStore.Config.SelectedTheme = found.Name;
        _configStore.Save();

        if (Application.Current != null)
        {
            Application.Current.Dispatcher.Invoke(() => ApplyResources(Application.Current.Resources, found));
        }

        ThemeChanged?.Invoke(found);
        return true;
    }

    public static void ApplyResources(ResourceDictionary res, ThemeDefinition t)
    {
        SetBrush(res, "BgWindow", t.WindowBg);
        SetBrush(res, "BgSidebar", t.SidebarBg);
        SetBrush(res, "BgTopbar", t.TopbarBg);
        SetBrush(res, "BgPanel", t.PanelBg);
        SetBrush(res, "BgCard", t.CardBg);
        SetBrush(res, "BgSurfaceAlt", t.SurfaceAlt);
        SetBrush(res, "BgHover", t.HoverBg);
        SetBrush(res, "BorderColor", t.Border);
        SetBrush(res, "BorderStrongColor", t.BorderStrong);
        SetBrush(res, "AccentColor", t.Accent);
        SetBrush(res, "AccentHoverColor", t.AccentHover);
        SetBrush(res, "AccentTextColor", t.AccentText);
        SetBrush(res, "TextPrimary", t.TextPrimary);
        SetBrush(res, "TextSecondary", t.TextSecondary);
        SetBrush(res, "TextMuted", t.TextMuted);
        SetBrush(res, "StatusSuccess", t.Success);
        SetBrush(res, "StatusWarning", t.Warning);
        SetBrush(res, "StatusDanger", t.Danger);
        SetBrush(res, "CleanBadgeBg", t.CleanBadgeBg);
        SetBrush(res, "CleanBadgeFg", t.CleanBadgeFg);
        SetBrush(res, "EditorBg", t.EditorBg);
        SetBrush(res, "EditorFg", t.EditorFg);

        res[SystemColors.WindowBrushKey] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(t.PanelBg));
        res[SystemColors.WindowTextBrushKey] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(t.TextPrimary));
        res[SystemColors.HighlightBrushKey] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(t.Accent));
        res[SystemColors.HighlightTextBrushKey] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(t.AccentText));
        res[SystemColors.InactiveSelectionHighlightBrushKey] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(t.HoverBg));
        res[SystemColors.InactiveSelectionHighlightTextBrushKey] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(t.TextPrimary));
        res[SystemColors.ControlBrushKey] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(t.CardBg));
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(c);
            brush.Freeze();
            res[key] = brush;
        }
        catch { }
    }

    private static ThemeDefinition? ParseThemeJson(string file)
    {
        string json = File.ReadAllText(file);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // Direct native schema if WindowBg exists
        if (root.TryGetProperty("WindowBg", out _) || root.TryGetProperty("windowBg", out _))
        {
            var t = JsonSerializer.Deserialize<ThemeDefinition>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (t != null)
            {
                if (string.IsNullOrWhiteSpace(t.Name))
                    t.Name = Path.GetFileNameWithoutExtension(file);
                return t;
            }
        }

        // Fallback mapper for potassium-themes style JSON keys
        string name = GetAnyColor(root, "name", "Name") ?? Path.GetFileNameWithoutExtension(file);
        string bg = NormalizeHex(GetAnyColor(root, "background", "Background", "bg", "main", "base"), "#0E0F13");
        string sidebar = NormalizeHex(GetAnyColor(root, "sidebar", "mantle", "secondary", "panel", "surface0"), "#13151B");
        string card = NormalizeHex(GetAnyColor(root, "surface", "card", "surface1", "editor", "secondaryBackground"), "#1C1F2A");
        string border = NormalizeHex(GetAnyColor(root, "border", "outline", "stroke", "overlay0"), "#2A2E3D");
        string accent = NormalizeHex(GetAnyColor(root, "accent", "primary", "highlight", "blue", "mauve"), "#7C5CFF");
        string text = NormalizeHex(GetAnyColor(root, "text", "foreground", "fg", "textPrimary"), "#ECEFF4");
        string muted = NormalizeHex(GetAnyColor(root, "subtext", "muted", "textSecondary", "overlay2"), "#727B8E");

        return new ThemeDefinition
        {
            Name = name,
            WindowBg = bg,
            SidebarBg = sidebar,
            TopbarBg = sidebar,
            PanelBg = sidebar,
            CardBg = card,
            SurfaceAlt = card,
            HoverBg = border,
            Border = border,
            BorderStrong = accent,
            Accent = accent,
            AccentHover = accent,
            TextPrimary = text,
            TextSecondary = text,
            TextMuted = muted,
            EditorBg = bg,
            EditorFg = text
        };
    }

    private static string? GetAnyColor(JsonElement root, params string[] keys)
    {
        foreach (string k in keys)
        {
            if (root.TryGetProperty(k, out var el) && el.ValueKind == JsonValueKind.String)
                return el.GetString();
        }
        return null;
    }

    private static string NormalizeHex(string? candidate, string fallback)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return fallback;
        string c = candidate.Trim();
        if (!c.StartsWith('#')) c = "#" + c;
        try { _ = ColorConverter.ConvertFromString(c); return c; }
        catch { return fallback; }
    }

    private static List<ThemeDefinition> CreateBuiltInThemes() => new()
    {
        new() {
            Name = "Potassium Dark", Category = "Potassium",
            WindowBg = "#0E0F13", SidebarBg = "#12141A", TopbarBg = "#12141A", PanelBg = "#161820", CardBg = "#1B1E28", SurfaceAlt = "#222634", HoverBg = "#2A2F40",
            Border = "#282D3D", BorderStrong = "#3B4259", Accent = "#7C5CFF", AccentHover = "#9176FF",
            TextPrimary = "#ECEFF4", TextSecondary = "#B8C0D0", TextMuted = "#737C91", EditorBg = "#0A0B0E", EditorFg = "#E2E8F0"
        },
        new() {
            Name = "OLED Black", Category = "Potassium",
            WindowBg = "#000000", SidebarBg = "#050507", TopbarBg = "#050507", PanelBg = "#09090D", CardBg = "#101016", SurfaceAlt = "#171720", HoverBg = "#1F1F2B",
            Border = "#1E1E28", BorderStrong = "#323244", Accent = "#6366F1", AccentHover = "#818CF8",
            TextPrimary = "#F8FAFC", TextSecondary = "#CBD5E1", TextMuted = "#64748B", EditorBg = "#000000", EditorFg = "#F1F5F9"
        },
        new() {
            Name = "Potassium Classic", Category = "Potassium",
            WindowBg = "#141414", SidebarBg = "#1A1A1A", TopbarBg = "#1A1A1A", PanelBg = "#1E1E1E", CardBg = "#252526", SurfaceAlt = "#2D2D30", HoverBg = "#37373D",
            Border = "#333337", BorderStrong = "#4A4A52", Accent = "#3B82F6", AccentHover = "#60A5FA",
            TextPrimary = "#F3F4F6", TextSecondary = "#D1D5DB", TextMuted = "#9CA3AF", EditorBg = "#111111", EditorFg = "#E5E7EB"
        },
        new() {
            Name = "Potassium Light", Category = "Light", IsLight = true,
            WindowBg = "#F1F5F9", SidebarBg = "#FFFFFF", TopbarBg = "#FFFFFF", PanelBg = "#F8FAFC", CardBg = "#FFFFFF", SurfaceAlt = "#E2E8F0", HoverBg = "#DBEAFE",
            Border = "#CBD5E1", BorderStrong = "#94A3B8", Accent = "#2563EB", AccentHover = "#1D4ED8",
            TextPrimary = "#0F172A", TextSecondary = "#334155", TextMuted = "#64748B", CleanBadgeBg = "#CCFBF1", CleanBadgeFg = "#0F766E", EditorBg = "#F8FAFC", EditorFg = "#0F172A"
        },
        new() {
            Name = "Catppuccin Mocha", Category = "Catppuccin",
            WindowBg = "#1E1E2E", SidebarBg = "#181825", TopbarBg = "#181825", PanelBg = "#1E1E2E", CardBg = "#313244", SurfaceAlt = "#45475A", HoverBg = "#585B70",
            Border = "#313244", BorderStrong = "#585B70", Accent = "#CBA6F7", AccentHover = "#B4BEFE", AccentText = "#11111B",
            TextPrimary = "#CDD6F4", TextSecondary = "#BAC2DE", TextMuted = "#A6ADC8", Success = "#A6E3A1", Warning = "#F9E2AF", Danger = "#F38BA8", EditorBg = "#11111B", EditorFg = "#CDD6F4"
        },
        new() {
            Name = "Catppuccin Macchiato", Category = "Catppuccin",
            WindowBg = "#24273A", SidebarBg = "#1E2030", TopbarBg = "#1E2030", PanelBg = "#24273A", CardBg = "#363A4F", SurfaceAlt = "#494D64", HoverBg = "#5B6078",
            Border = "#363A4F", BorderStrong = "#5B6078", Accent = "#8AADF4", AccentHover = "#B7BDF8", AccentText = "#181926",
            TextPrimary = "#CAD3F5", TextSecondary = "#B8C0E0", TextMuted = "#A5ADCB", Success = "#A6DA95", Warning = "#EED49F", Danger = "#ED8796", EditorBg = "#181926", EditorFg = "#CAD3F5"
        },
        new() {
            Name = "Catppuccin Frappe", Category = "Catppuccin",
            WindowBg = "#303446", SidebarBg = "#292C3C", TopbarBg = "#292C3C", PanelBg = "#303446", CardBg = "#414559", SurfaceAlt = "#51576D", HoverBg = "#626880",
            Border = "#414559", BorderStrong = "#626880", Accent = "#CA9EE6", AccentHover = "#BABBF1", AccentText = "#232634",
            TextPrimary = "#C6D0F5", TextSecondary = "#B5BFE2", TextMuted = "#A5ADCE", Success = "#A6D189", Warning = "#E5C890", Danger = "#E78284", EditorBg = "#232634", EditorFg = "#C6D0F5"
        },
        new() {
            Name = "Catppuccin Latte", Category = "Light", IsLight = true,
            WindowBg = "#EFF1F5", SidebarBg = "#E6E9EF", TopbarBg = "#E6E9EF", PanelBg = "#EFF1F5", CardBg = "#FFFFFF", SurfaceAlt = "#DCE0E8", HoverBg = "#CCD0DA",
            Border = "#BCC0CC", BorderStrong = "#9CA0B0", Accent = "#8839EF", AccentHover = "#7287FD",
            TextPrimary = "#4C4F69", TextSecondary = "#5C5F77", TextMuted = "#6C6F85", Success = "#40A02B", Warning = "#DF8E1D", Danger = "#D20F39", CleanBadgeBg = "#CCFBF1", CleanBadgeFg = "#179299", EditorBg = "#FFFFFF", EditorFg = "#4C4F69"
        },
        new() {
            Name = "Tokyo Night", Category = "Developer",
            WindowBg = "#1A1B26", SidebarBg = "#16161E", TopbarBg = "#16161E", PanelBg = "#1A1B26", CardBg = "#24283B", SurfaceAlt = "#292E42", HoverBg = "#343B58",
            Border = "#292E42", BorderStrong = "#414868", Accent = "#7AA2F7", AccentHover = "#BB9AF7", AccentText = "#15161E",
            TextPrimary = "#C0CAF5", TextSecondary = "#A9B1D6", TextMuted = "#565F89", Success = "#9ECE6A", Warning = "#E0AF68", Danger = "#F7768E", EditorBg = "#13141C", EditorFg = "#C0CAF5"
        },
        new() {
            Name = "Dracula", Category = "Developer",
            WindowBg = "#282A36", SidebarBg = "#21222C", TopbarBg = "#21222C", PanelBg = "#282A36", CardBg = "#343746", SurfaceAlt = "#44475A", HoverBg = "#4D5168",
            Border = "#44475A", BorderStrong = "#6272A4", Accent = "#BD93F9", AccentHover = "#FF79C6", AccentText = "#1E1F29",
            TextPrimary = "#F8F8F2", TextSecondary = "#D6D8E0", TextMuted = "#6272A4", Success = "#50FA7B", Warning = "#F1FA8C", Danger = "#FF5555", EditorBg = "#1E1F29", EditorFg = "#F8F8F2"
        },
        new() {
            Name = "Nord", Category = "Developer",
            WindowBg = "#2E3440", SidebarBg = "#272C36", TopbarBg = "#272C36", PanelBg = "#2E3440", CardBg = "#3B4252", SurfaceAlt = "#434C5E", HoverBg = "#4C566A",
            Border = "#434C5E", BorderStrong = "#4C566A", Accent = "#88C0D0", AccentHover = "#81A1C1", AccentText = "#242933",
            TextPrimary = "#ECEFF4", TextSecondary = "#E5E9F0", TextMuted = "#909EB5", Success = "#A3BE8C", Warning = "#EBCB8B", Danger = "#BF616A", EditorBg = "#242933", EditorFg = "#ECEFF4"
        },
        new() {
            Name = "Gruvbox Dark", Category = "Developer",
            WindowBg = "#282828", SidebarBg = "#1D2021", TopbarBg = "#1D2021", PanelBg = "#282828", CardBg = "#3C3836", SurfaceAlt = "#504945", HoverBg = "#665C54",
            Border = "#504945", BorderStrong = "#665C54", Accent = "#FE8019", AccentHover = "#FABD2F", AccentText = "#1D2021",
            TextPrimary = "#EBDBB2", TextSecondary = "#D5C4A1", TextMuted = "#A89984", Success = "#B8BB26", Warning = "#FABD2F", Danger = "#FB4934", EditorBg = "#1D2021", EditorFg = "#EBDBB2"
        },
        new() {
            Name = "Midnight Blue", Category = "Potassium",
            WindowBg = "#090E1A", SidebarBg = "#0D1424", TopbarBg = "#0D1424", PanelBg = "#10182C", CardBg = "#162038", SurfaceAlt = "#1E2B4A", HoverBg = "#26375E",
            Border = "#1F2D4D", BorderStrong = "#334A7D", Accent = "#38BDF8", AccentHover = "#60A5FA", AccentText = "#082F49",
            TextPrimary = "#E2E8F0", TextSecondary = "#94A3B8", TextMuted = "#64748B", EditorBg = "#060A14", EditorFg = "#E2E8F0"
        },
        new() {
            Name = "One Dark Pro", Category = "Developer",
            WindowBg = "#282C34", SidebarBg = "#21252B", TopbarBg = "#21252B", PanelBg = "#282C34", CardBg = "#2C313C", SurfaceAlt = "#353B45", HoverBg = "#3E4451",
            Border = "#353B45", BorderStrong = "#4B5263", Accent = "#61AFEF", AccentHover = "#C678DD", AccentText = "#181A1F",
            TextPrimary = "#ABB2BF", TextSecondary = "#9DA5B4", TextMuted = "#5C6370", Success = "#98C379", Warning = "#E5C07B", Danger = "#E06C75", EditorBg = "#1E2227", EditorFg = "#ABB2BF"
        },
        new() {
            Name = "Monokai Pro", Category = "Developer",
            WindowBg = "#2D2A2E", SidebarBg = "#221F22", TopbarBg = "#221F22", PanelBg = "#2D2A2E", CardBg = "#383539", SurfaceAlt = "#403E41", HoverBg = "#4D4A4F",
            Border = "#403E41", BorderStrong = "#5B595C", Accent = "#FFD866", AccentHover = "#FF6188", AccentText = "#221F22",
            TextPrimary = "#FCFCFA", TextSecondary = "#C1C0C0", TextMuted = "#727072", Success = "#A9DC76", Warning = "#FC9867", Danger = "#FF6188", EditorBg = "#1E1C1F", EditorFg = "#FCFCFA"
        },
        new() {
            Name = "Rose Pine", Category = "Developer",
            WindowBg = "#191724", SidebarBg = "#1F1D2E", TopbarBg = "#1F1D2E", PanelBg = "#1F1D2E", CardBg = "#26233A", SurfaceAlt = "#312E49", HoverBg = "#403D52",
            Border = "#2A273F", BorderStrong = "#524F67", Accent = "#EBBCBA", AccentHover = "#C4A7E7", AccentText = "#191724",
            TextPrimary = "#E0DEF4", TextSecondary = "#908CAA", TextMuted = "#6E6A86", Success = "#9CCFD8", Warning = "#F6C177", Danger = "#EB6F92", EditorBg = "#14121E", EditorFg = "#E0DEF4"
        },
        new() {
            Name = "Kanagawa", Category = "Developer",
            WindowBg = "#1F1F28", SidebarBg = "#16161D", TopbarBg = "#16161D", PanelBg = "#1F1F28", CardBg = "#2A2A37", SurfaceAlt = "#363646", HoverBg = "#54546D",
            Border = "#2A2A37", BorderStrong = "#54546D", Accent = "#7E9CD8", AccentHover = "#957FB8", AccentText = "#16161D",
            TextPrimary = "#DCD7BA", TextSecondary = "#C8C093", TextMuted = "#727169", Success = "#98BB6C", Warning = "#E6C384", Danger = "#E82424", EditorBg = "#16161D", EditorFg = "#DCD7BA"
        },
        new() {
            Name = "Everforest Dark", Category = "Developer",
            WindowBg = "#2D353B", SidebarBg = "#232A2E", TopbarBg = "#232A2E", PanelBg = "#2D353B", CardBg = "#343F44", SurfaceAlt = "#3D484D", HoverBg = "#475258",
            Border = "#3D484D", BorderStrong = "#4F585E", Accent = "#A7C080", AccentHover = "#83C092", AccentText = "#232A2E",
            TextPrimary = "#D3C6AA", TextSecondary = "#9DA9A0", TextMuted = "#7A8478", Success = "#A7C080", Warning = "#DBBC7F", Danger = "#E67E80", EditorBg = "#232A2E", EditorFg = "#D3C6AA"
        },
        new() {
            Name = "Solarized Dark", Category = "Developer",
            WindowBg = "#002B36", SidebarBg = "#073642", TopbarBg = "#073642", PanelBg = "#002B36", CardBg = "#073642", SurfaceAlt = "#0D4756", HoverBg = "#155566",
            Border = "#0D4756", BorderStrong = "#586E75", Accent = "#268BD2", AccentHover = "#2AA198",
            TextPrimary = "#EEE8D5", TextSecondary = "#93A1A1", TextMuted = "#657B83", Success = "#859900", Warning = "#B58900", Danger = "#DC322F", EditorBg = "#00212B", EditorFg = "#EEE8D5"
        },
        new() {
            Name = "Windows Vista Retro", Category = "Retro",
            WindowBg = "#16202C", SidebarBg = "#1E2C3C", TopbarBg = "#24364A", PanelBg = "#1B2838", CardBg = "#233346", SurfaceAlt = "#2C4058", HoverBg = "#36506E",
            Border = "#3B5978", BorderStrong = "#6292C4", Accent = "#4FA3FF", AccentHover = "#7CC0FF", AccentText = "#0A1929",
            TextPrimary = "#F0F6FC", TextSecondary = "#B8D0E8", TextMuted = "#7A9AB8", Success = "#4ADE80", Warning = "#FACC15", Danger = "#FB7185", EditorBg = "#0F1721", EditorFg = "#E2EEF9"
        }
    };
}
