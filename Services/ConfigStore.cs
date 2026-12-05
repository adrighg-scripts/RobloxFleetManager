using System.IO;
using System.Text.Json;
using RobloxFleetManager.Models;

namespace RobloxFleetManager.Services;

public sealed class ConfigStore
{
    public static string AppDataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobloxFleetManager");

    public static string ConfigPath { get; } = Path.Combine(AppDataDir, "config.json");
    public static string VersionsCacheDir { get; } = Path.Combine(AppDataDir, "Versions");
    public static string ThemesDir { get; } = Path.Combine(AppDataDir, "Themes");
    public static string LogsDir { get; } = Path.Combine(AppDataDir, "Logs");
    public static string IsolatedProfilesDir { get; } = Path.Combine(AppDataDir, "IsolatedProfiles");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    public AppConfig Config { get; private set; } = new();

    public ConfigStore()
    {
        Directory.CreateDirectory(AppDataDir);
        Directory.CreateDirectory(VersionsCacheDir);
        Directory.CreateDirectory(ThemesDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(IsolatedProfilesDir);
        Load();
    }

    public void Load()
    {
        lock (_lock)
        {
            if (!File.Exists(ConfigPath))
            {
                Config = new AppConfig();
                Save();
                return;
            }
            try
            {
                string json = File.ReadAllText(ConfigPath);
                int fileVer = 1;
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.TryGetProperty("ConfigVersion", out var cv) && cv.TryGetInt32(out int parsedVer))
                        fileVer = parsedVer;
                }

                Config = JsonSerializer.Deserialize<AppConfig>(json, JsonOpts) ?? new AppConfig();
                if (fileVer < 8)
                {
                    // Enable safe InGame-only RAM trim + EcoQoS (>= 45s uptime) and lighter 800x450 source buffers
                    Config.AutoTrimMemory = true;
                    Config.EnableEcoQoS = true;
                    Config.LowerBackgroundPriority = true;
                    Config.Disable3dRenderingInBackground = false;
                    Config.MemoryTrimIntervalSeconds = 45;
                    Config.SourceRenderWidth = 800;
                    Config.SourceRenderHeight = 450;
                    Config.JoinTimeoutSeconds = Math.Max(Config.JoinTimeoutSeconds, 75);
                    Config.SoftReconnectGraceSeconds = Math.Max(Config.SoftReconnectGraceSeconds, 30);
                    Config.GridTileWidth = 288;
                    Config.GridTileHeight = 190;
                    Config.AutoStartPotassiumHidden = true;
                    Config.HidePotassiumWindow = true;
                    Config.ConfigVersion = 8;
                    Save();
                }
            }
            catch
            {
                Config = new AppConfig();
            }
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            string json = JsonSerializer.Serialize(Config, JsonOpts);
            File.WriteAllText(ConfigPath, json);
        }
    }
}
