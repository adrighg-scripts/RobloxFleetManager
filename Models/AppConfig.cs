using System.IO;
using System.Text.Json.Serialization;

namespace RobloxFleetManager.Models;

public enum ExecutorAccessMode
{
    AllowExecutor = 0,
    CleanNeverTouch = 1
}

public sealed class AccountConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Alias { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public long UserId { get; set; }
    public string EncryptedCookie { get; set; } = string.Empty;
    public string EncryptedPassword { get; set; } = string.Empty;
    public long TargetPlaceId { get; set; }
    public string PrivateServerUrl { get; set; } = string.Empty;
    public string TargetJobId { get; set; } = string.Empty;
    /// <summary>
    /// Empty means "Use Global Default Version". Otherwise a specific Roblox hash like "version-a6be0dc9d0dd480e".
    /// </summary>
    public string PinnedVersion { get; set; } = string.Empty;
    public ExecutorAccessMode ExecutorMode { get; set; } = ExecutorAccessMode.AllowExecutor;
    public bool Enabled { get; set; } = true;
    public bool AutoStartOnLaunch { get; set; }
    public bool AlwaysNormalMode { get; set; }
    public bool AutoRestart { get; set; } = true;
    public string GroupName { get; set; } = "Default";
    public string Notes { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsCleanIsolated => ExecutorMode == ExecutorAccessMode.CleanNeverTouch;

    [JsonIgnore]
    public bool HasCookie => !string.IsNullOrWhiteSpace(EncryptedCookie);
}

public sealed class AppConfig
{
    public int ConfigVersion { get; set; } = 8;
    public string SelectedTheme { get; set; } = "Potassium Dark";
    public string GlobalRobloxVersion { get; set; } = string.Empty;
    public long DefaultPlaceId { get; set; } = 0;
    public string LastJoinJobId { get; set; } = string.Empty;
    public string LastFollowUsername { get; set; } = string.Empty;
    public bool HideUsernames { get; set; }
    public List<SavedPlaceEntry> SavedPlaces { get; set; } = new();
    public int ApiPort { get; set; } = 48910;
    public bool AutoDeployPotassiumBridge { get; set; } = true;
    public string PotassiumAutoexecPath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Potassium", "autoexec");
    public string PotassiumExePath { get; set; } = string.Empty;
    public bool HidePotassiumWindow { get; set; } = true;
    public bool AutoStartPotassiumHidden { get; set; } = true;
    public bool StrictCleanBlockExecutorLaunch { get; set; } = true;
    public bool AutoReLoginExpiredAccounts { get; set; } = true;
    public bool AdoptExistingRobloxOnStartup { get; set; } = true;
    public bool SkipAutoStartIfAlreadyValid { get; set; } = true;
    public List<string> RecentScripts { get; set; } = new();

    // Performance & Resource Optimization
    public int StaggerLaunchSeconds { get; set; } = 15;
    public int BackgroundFpsCap { get; set; } = 8;
    public int FocusFpsCap { get; set; } = 60;
    public bool Disable3dRenderingInBackground { get; set; } = true;
    public bool MuteBackgroundAudio { get; set; } = true;
    public bool EnableEcoQoS { get; set; } = true;
    public bool LowerBackgroundPriority { get; set; } = true;
    public bool AutoTrimMemory { get; set; } = true;
    public int MemoryTrimIntervalSeconds { get; set; } = 45;
    public bool HideTaskbarButtons { get; set; } = true;
    public int SourceRenderWidth { get; set; } = 800;
    public int SourceRenderHeight { get; set; } = 450;
    public int GridTileWidth { get; set; } = 288;
    public int GridTileHeight { get; set; } = 190;

    // Watchdog & Recovery
    public bool WatchdogEnabled { get; set; } = true;
    public bool DetectInternetOutage { get; set; } = true;
    public int SoftReconnectGraceSeconds { get; set; } = 30;
    public int JoinTimeoutSeconds { get; set; } = 75;
    public int HeartbeatTimeoutSeconds { get; set; } = 45;
    public int HomeStuckGraceSeconds { get; set; } = 28;
    public int RestartCooldownSeconds { get; set; } = 6;

    // Selected Exploit on WEAO
    public string SelectedExploitSlug { get; set; } = "potassium";

    public List<string> AutoLaunchGroups { get; set; } = new();
    public List<string> NormalModeGroups { get; set; } = new();
    public string ActiveExecutorId { get; set; } = string.Empty;
    public List<ExecutorProfile> ExecutorProfiles { get; set; } = new();
    public List<AccountConfig> Accounts { get; set; } = new();
}

public sealed class ExecutorProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = string.Empty;
    public string ExePath { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string AutoexecPath { get; set; } = string.Empty;
    public string ScriptsPath { get; set; } = string.Empty;
    public string WeaoSlug { get; set; } = string.Empty;
    public bool IsCustom { get; set; }

    public string EffectiveProcessName => !string.IsNullOrWhiteSpace(ProcessName)
        ? ProcessName.Replace(".exe", "", StringComparison.OrdinalIgnoreCase).Trim()
        : (!string.IsNullOrWhiteSpace(ExePath) ? Path.GetFileNameWithoutExtension(ExePath) : Name);
}

public sealed class SavedPlaceEntry
{
    public long PlaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public long UniverseId { get; set; }
    public string IconUrl { get; set; } = string.Empty;
}
