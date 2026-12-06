using System.Diagnostics;
using System.IO;
using RobloxFleetManager.Models;

namespace RobloxFleetManager.Services;

public static class ExecutorDiscoveryService
{
    private sealed record KnownExecutorSpec(
        string Id,
        string Name,
        string ProcessName,
        string ExeName,
        string WeaoSlug,
        string[] LocalFolderNames,
        string[] ExtraDirs);

    private static readonly string LocalApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string RoamingApp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string DocsDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    private static readonly string DesktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    private static readonly string DownloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    private static readonly string ProgramsDir = Path.Combine(LocalApp, "Programs");
    private static readonly string ProgramDataDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    private static readonly KnownExecutorSpec[] KnownSpecs =
    {
        new("potassium", "Potassium", "Potassium", "Potassium.exe", "potassium",
            new[] { "Potassium" },
            new[] { Path.Combine(DocsDir, "Executors") }),
        new("wave", "Wave", "Wave", "Wave.exe", "wave",
            new[] { "Wave" },
            new[] { Path.Combine(RoamingApp, "Wave"), Path.Combine(DocsDir, "Executors") }),
        new("seliware", "Seliware", "Seliware", "Seliware.exe", "seliware",
            new[] { "Seliware" },
            new[] { Path.Combine(RoamingApp, "Seliware"), Path.Combine(DocsDir, "Executors") }),
        new("solara", "Solara", "Solara", "Solara.exe", "solara",
            new[] { "Solara", "BootstrapperNew" },
            new[] { Path.Combine(ProgramDataDir, "Solara"), Path.Combine(DocsDir, "Solara") }),
        new("xeno", "Xeno", "Xeno", "Xeno.exe", "xeno",
            new[] { "Xeno" },
            new[] { Path.Combine(DocsDir, "Executors") }),
        new("velocity", "Velocity", "Velocity", "Velocity.exe", "velocity",
            new[] { "Velocity" },
            new[] { Path.Combine(DocsDir, "Executors") }),
        new("swift", "Swift", "Swift", "Swift.exe", "swift",
            new[] { "Swift" },
            new[] { Path.Combine(DocsDir, "Executors") }),
        new("bunni", "Bunni", "Bunni", "Bunni.exe", "bunni",
            new[] { "Bunni" },
            new[] { Path.Combine(DocsDir, "Executors") }),
        new("volcano", "Volcano", "Volcano", "Volcano.exe", "volcano",
            new[] { "Volcano" },
            new[] { Path.Combine(DocsDir, "Executors") }),
        new("zenith", "Zenith", "Zenith", "Zenith.exe", "zenith",
            new[] { "Zenith" },
            new[] { Path.Combine(DocsDir, "Executors") }),
        new("awp", "AWP", "AWP", "AWP.exe", "awp",
            new[] { "AWP" },
            new[] { Path.Combine(DocsDir, "Executors") }),
        new("sirhurt", "SirHurt", "SirHurt", "SirHurt.exe", "sirhurt",
            new[] { "SirHurt" },
            new[] { Path.Combine(RoamingApp, "SirHurt") }),
    };

    public static void InitializeAndDiscover(AppConfig cfg)
    {
        cfg.ExecutorProfiles ??= new List<ExecutorProfile>();

        // Migrate legacy Potassium fields if user configured custom exe/autoexec before multi-executor support
        bool legacyPotassiumConfigured = !string.IsNullOrWhiteSpace(cfg.PotassiumExePath) && File.Exists(cfg.PotassiumExePath);

        var discovered = DetectInstalledExecutors(cfg);
        foreach (var det in discovered)
        {
            var existing = cfg.ExecutorProfiles.FirstOrDefault(p =>
                p.Id.Equals(det.Id, StringComparison.OrdinalIgnoreCase) ||
                (!p.IsCustom && p.Name.Equals(det.Name, StringComparison.OrdinalIgnoreCase)));

            if (existing == null)
            {
                cfg.ExecutorProfiles.Add(det);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(existing.ExePath) || !File.Exists(existing.ExePath))
                    existing.ExePath = det.ExePath;
                if (string.IsNullOrWhiteSpace(existing.AutoexecPath) || !Directory.Exists(existing.AutoexecPath))
                    existing.AutoexecPath = det.AutoexecPath;
                if (string.IsNullOrWhiteSpace(existing.ScriptsPath) || !Directory.Exists(existing.ScriptsPath))
                    existing.ScriptsPath = det.ScriptsPath;
                if (string.IsNullOrWhiteSpace(existing.ProcessName))
                    existing.ProcessName = det.ProcessName;
                if (string.IsNullOrWhiteSpace(existing.WeaoSlug))
                    existing.WeaoSlug = det.WeaoSlug;
            }
        }

        // Remove unconfigured non-custom phantom profiles that don't actually exist on disk anymore
        cfg.ExecutorProfiles.RemoveAll(p => !p.IsCustom && !IsProfilePresentOnDiskOrRunning(p));

        if (legacyPotassiumConfigured && !cfg.ExecutorProfiles.Any(p => p.Id.Equals("potassium", StringComparison.OrdinalIgnoreCase)))
        {
            cfg.ExecutorProfiles.Add(new ExecutorProfile
            {
                Id = "potassium",
                Name = "Potassium",
                ProcessName = "Potassium",
                ExePath = cfg.PotassiumExePath,
                AutoexecPath = string.IsNullOrWhiteSpace(cfg.PotassiumAutoexecPath)
                    ? Path.Combine(LocalApp, "Potassium", "autoexec")
                    : cfg.PotassiumAutoexecPath,
                ScriptsPath = Path.Combine(LocalApp, "Potassium", "scripts"),
                WeaoSlug = "potassium",
                IsCustom = false
            });
        }

        // Select best active executor if none or previously selected no longer exists
        var active = GetActiveProfile(cfg);
        if (active == null)
        {
            active = ChooseBestDefaultProfile(cfg);
            cfg.ActiveExecutorId = active?.Id ?? string.Empty;
        }

        SyncConfigFromActiveProfile(cfg);
    }

    public static ExecutorProfile? GetActiveProfile(AppConfig cfg)
    {
        if (string.IsNullOrWhiteSpace(cfg.ActiveExecutorId)) return null;
        return cfg.ExecutorProfiles.FirstOrDefault(p => p.Id.Equals(cfg.ActiveExecutorId, StringComparison.OrdinalIgnoreCase));
    }

    public static void SyncConfigFromActiveProfile(AppConfig cfg)
    {
        var active = GetActiveProfile(cfg);
        if (active == null)
        {
            InstanceState.ActiveExecutorLabel = "Executor";
            return;
        }

        InstanceState.ActiveExecutorLabel = string.IsNullOrWhiteSpace(active.Name) ? "Executor" : active.Name;
        cfg.PotassiumExePath = active.ExePath;
        if (!string.IsNullOrWhiteSpace(active.AutoexecPath))
            cfg.PotassiumAutoexecPath = active.AutoexecPath;
        if (!string.IsNullOrWhiteSpace(active.WeaoSlug))
            cfg.SelectedExploitSlug = active.WeaoSlug;
    }

    public static bool IsProfilePresentOnDiskOrRunning(ExecutorProfile p)
    {
        if (!string.IsNullOrWhiteSpace(p.ExePath) && File.Exists(p.ExePath)) return true;
        if (!string.IsNullOrWhiteSpace(p.AutoexecPath) && Directory.Exists(p.AutoexecPath)) return true;
        try
        {
            if (!string.IsNullOrWhiteSpace(p.EffectiveProcessName) &&
                Process.GetProcessesByName(p.EffectiveProcessName).Length > 0)
                return true;
        }
        catch { }
        return false;
    }

    private static ExecutorProfile? ChooseBestDefaultProfile(AppConfig cfg)
    {
        // Prefer currently running executor first
        foreach (var p in cfg.ExecutorProfiles)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(p.EffectiveProcessName) &&
                    Process.GetProcessesByName(p.EffectiveProcessName).Length > 0)
                    return p;
            }
            catch { }
        }

        // Next prefer one with an existing .exe + autoexec
        return cfg.ExecutorProfiles.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.ExePath) && File.Exists(p.ExePath))
               ?? cfg.ExecutorProfiles.FirstOrDefault();
    }

    public static List<ExecutorProfile> DetectInstalledExecutors(AppConfig cfg)
    {
        var results = new List<ExecutorProfile>();

        foreach (var spec in KnownSpecs)
        {
            string exePath = string.Empty;
            string autoexecPath = string.Empty;
            string scriptsPath = string.Empty;

            // 1. Running process takes highest priority
            try
            {
                var running = Process.GetProcessesByName(spec.ProcessName).FirstOrDefault();
                string? m = running?.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(m) && File.Exists(m))
                    exePath = m;
            }
            catch { }

            // 2. Check LocalAppData\<Name>, Programs, Desktop, Downloads and extra directories
            var candidateRoots = new List<string>();
            foreach (string fn in spec.LocalFolderNames)
            {
                candidateRoots.Add(Path.Combine(LocalApp, fn));
                candidateRoots.Add(Path.Combine(DesktopDir, fn));
                candidateRoots.Add(Path.Combine(DownloadsDir, fn));
            }
            candidateRoots.Add(Path.Combine(ProgramsDir, spec.Name));
            candidateRoots.Add(Path.Combine(DesktopDir, spec.Name));
            candidateRoots.Add(Path.Combine(DownloadsDir, spec.Name));
            candidateRoots.AddRange(spec.ExtraDirs);

            foreach (string root in candidateRoots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(root)) continue;

                string ae = Path.Combine(root, "autoexec");
                if (string.IsNullOrEmpty(autoexecPath) && Directory.Exists(ae))
                    autoexecPath = ae;

                string sc = Path.Combine(root, "scripts");
                if (string.IsNullOrEmpty(scriptsPath) && Directory.Exists(sc))
                    scriptsPath = sc;

                if (string.IsNullOrEmpty(exePath))
                {
                    string direct = Path.Combine(root, spec.ExeName);
                    if (File.Exists(direct))
                    {
                        exePath = direct;
                    }
                    else
                    {
                        try
                        {
                            var found = Directory.GetFiles(root, spec.ExeName, SearchOption.AllDirectories)
                                .OrderBy(p => p.Length)
                                .FirstOrDefault();
                            if (!string.IsNullOrEmpty(found))
                                exePath = found;
                        }
                        catch { }
                    }
                }
            }

            // Legacy Potassium path fallback from existing config
            if (spec.Id == "potassium" && string.IsNullOrEmpty(exePath) &&
                !string.IsNullOrWhiteSpace(cfg.PotassiumExePath) && File.Exists(cfg.PotassiumExePath))
            {
                exePath = cfg.PotassiumExePath;
            }

            // If exe found in a folder that also has autoexec/scripts, prefer those
            if (!string.IsNullOrEmpty(exePath))
            {
                string exeDir = Path.GetDirectoryName(exePath) ?? "";
                if (string.IsNullOrEmpty(autoexecPath) && Directory.Exists(Path.Combine(exeDir, "autoexec")))
                    autoexecPath = Path.Combine(exeDir, "autoexec");
                if (string.IsNullOrEmpty(scriptsPath) && Directory.Exists(Path.Combine(exeDir, "scripts")))
                    scriptsPath = Path.Combine(exeDir, "scripts");
            }

            if (!string.IsNullOrEmpty(exePath) || !string.IsNullOrEmpty(autoexecPath))
            {
                // Ensure reasonable default folders for autoexec/scripts if only one side was found
                string baseDir = !string.IsNullOrEmpty(autoexecPath)
                    ? (Directory.GetParent(autoexecPath)?.FullName ?? LocalApp)
                    : (Path.GetDirectoryName(exePath) ?? Path.Combine(LocalApp, spec.Name));
                if (string.IsNullOrEmpty(autoexecPath))
                    autoexecPath = Path.Combine(baseDir, "autoexec");
                if (string.IsNullOrEmpty(scriptsPath))
                    scriptsPath = Path.Combine(baseDir, "scripts");

                results.Add(new ExecutorProfile
                {
                    Id = spec.Id,
                    Name = spec.Name,
                    ProcessName = spec.ProcessName,
                    ExePath = exePath,
                    AutoexecPath = autoexecPath,
                    ScriptsPath = scriptsPath,
                    WeaoSlug = spec.WeaoSlug,
                    IsCustom = false
                });
            }
        }

        // Fallback generic scan: look in Documents\Executors\<Folder>, LocalAppData, Programs, Desktop and Downloads for unknown executors with autoexec\ + .exe
        var scanRoots = new[] { Path.Combine(DocsDir, "Executors"), LocalApp, ProgramsDir, DesktopDir, DownloadsDir };
        foreach (string scanRoot in scanRoots)
        {
            if (!Directory.Exists(scanRoot)) continue;
            try
            {
                foreach (string dir in Directory.GetDirectories(scanRoot))
                {
                    string folderName = Path.GetFileName(dir);
                    if (results.Any(r => r.Name.Equals(folderName, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    string ae = Path.Combine(dir, "autoexec");
                    string sc = Path.Combine(dir, "scripts");
                    if (!Directory.Exists(ae)) continue;

                    string? exe = null;
                    try
                    {
                        exe = Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
                            .FirstOrDefault(f => !Path.GetFileName(f).Contains("unins", StringComparison.OrdinalIgnoreCase));
                    }
                    catch { }

                    // Require either scripts/ beside autoexec/ or an .exe inside to avoid false positives
                    if (string.IsNullOrEmpty(exe) && !Directory.Exists(sc)) continue;

                    results.Add(new ExecutorProfile
                    {
                        Id = "det_" + folderName.ToLowerInvariant().Replace(" ", "_"),
                        Name = folderName,
                        ProcessName = exe != null ? Path.GetFileNameWithoutExtension(exe) : folderName,
                        ExePath = exe ?? string.Empty,
                        AutoexecPath = ae,
                        ScriptsPath = sc,
                        WeaoSlug = folderName.ToLowerInvariant(),
                        IsCustom = false
                    });
                }
            }
            catch { }
        }

        return results;
    }
}
