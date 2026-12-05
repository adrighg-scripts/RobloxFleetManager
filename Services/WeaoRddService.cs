using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace RobloxFleetManager.Services;

public sealed class WeaoVersionEntry
{
    public string VersionHash { get; set; } = string.Empty;
    public string ClientVersion { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;
    public string Channel { get; set; } = "LIVE";
    public bool IsCurrent { get; set; }
    public bool IsPast { get; set; }
    public bool IsInstalled { get; set; }
    public string InstalledPath { get; set; } = string.Empty;
}

public sealed class WeaoExploitStatus
{
    public string Title { get; set; } = "Executor";
    public string ExecutorVersion { get; set; } = "-";
    public bool IsOnline { get; set; }
    public string RequiredRobloxVersion { get; set; } = string.Empty;
    public string UpdatedDate { get; set; } = string.Empty;
    public int SuncPercentage { get; set; }
    public int UncPercentage { get; set; }
    public bool MultiInject { get; set; }
    public bool Detected { get; set; }
    public string StatusSummary => IsOnline
        ? $"ONLINE (v{ExecutorVersion} · {SuncPercentage}% sUNC)"
        : $"UPDATING / OFFLINE (v{ExecutorVersion})";
}

public sealed class WeaoRddService
{
    private static readonly HttpClient Http = CreateClient();

    private static readonly string[] CdnHosts =
    {
        "https://setup-aws.rbxcdn.com",
        "https://setup.rbxcdn.com"
    };

    // Exact extract root mapping matching https://rdd.weao.gg/js/rdd.js
    private static readonly Dictionary<string, string> WindowsExtractRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RobloxApp.zip"] = "",
        ["redist.zip"] = "",
        ["shaders.zip"] = "shaders/",
        ["ssl.zip"] = "ssl/",
        ["WebView2.zip"] = "",
        ["WebView2RuntimeInstaller.zip"] = "WebView2RuntimeInstaller/",
        ["content-avatar.zip"] = "content/avatar/",
        ["content-configs.zip"] = "content/configs/",
        ["content-fonts.zip"] = "content/fonts/",
        ["content-sky.zip"] = "content/sky/",
        ["content-sounds.zip"] = "content/sounds/",
        ["content-textures2.zip"] = "content/textures/",
        ["content-models.zip"] = "content/models/",
        ["content-platform-fonts.zip"] = "PlatformContent/pc/fonts/",
        ["content-platform-dictionaries.zip"] = "PlatformContent/pc/shared_compression_dictionaries/",
        ["content-terrain.zip"] = "PlatformContent/pc/terrain/",
        ["content-textures3.zip"] = "PlatformContent/pc/textures/",
        ["extracontent-luapackages.zip"] = "ExtraContent/LuaPackages/",
        ["extracontent-translations.zip"] = "ExtraContent/translations/",
        ["extracontent-models.zip"] = "ExtraContent/models/",
        ["extracontent-textures.zip"] = "ExtraContent/textures/",
        ["extracontent-places.zip"] = "ExtraContent/places/"
    };

    public WeaoVersionEntry? CurrentVersion { get; private set; }
    public WeaoVersionEntry? PastVersion { get; private set; }
    public WeaoExploitStatus? ExecutorStatus { get; private set; }
    public List<WeaoVersionEntry> KnownVersions { get; private set; } = new();
    public string LastError { get; private set; } = string.Empty;

    public event Action? StatusRefreshed;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "WEAO-3PService");
        return client;
    }

    public async Task RefreshAsync(string exploitSlug = "potassium", CancellationToken ct = default)
    {
        try
        {
            var curTask = FetchVersionAsync("https://weao.xyz/api/versions/current", true, ct);
            var pastTask = FetchVersionAsync("https://weao.xyz/api/versions/past", false, ct);
            var expTask = string.IsNullOrWhiteSpace(exploitSlug)
                ? Task.FromResult<WeaoExploitStatus?>(null)
                : FetchExploitAsync($"https://weao.xyz/api/status/exploits/{Uri.EscapeDataString(exploitSlug.Trim())}", ct);

            await Task.WhenAll(curTask, pastTask, expTask);

            CurrentVersion = await curTask;
            PastVersion = await pastTask;
            ExecutorStatus = await expTask;
            LastError = string.Empty;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        RebuildKnownVersions();
        StatusRefreshed?.Invoke();
    }

    private static async Task<WeaoVersionEntry?> FetchVersionAsync(string url, bool isCurrent, CancellationToken ct)
    {
        try
        {
            string json = await Http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string hash = root.TryGetProperty("Windows", out var w) ? (w.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(hash)) return null;

            string date = root.TryGetProperty("WindowsDate", out var wd) ? (wd.GetString() ?? "") : "";
            string clientVer = "";
            if (root.TryGetProperty("WindowsResponse", out var wr) && wr.TryGetProperty("version", out var v))
                clientVer = v.GetString() ?? "";

            return new WeaoVersionEntry
            {
                VersionHash = hash,
                ClientVersion = clientVer,
                Date = date,
                IsCurrent = isCurrent,
                IsPast = !isCurrent
            };
        }
        catch
        {
            return null;
        }
    }

    private static async Task<WeaoExploitStatus?> FetchExploitAsync(string url, CancellationToken ct)
    {
        try
        {
            string json = await Http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            return new WeaoExploitStatus
            {
                Title = root.TryGetProperty("title", out var t) ? (t.GetString() ?? "Executor") : "Executor",
                ExecutorVersion = root.TryGetProperty("version", out var v) ? (v.GetString() ?? "-") : "-",
                IsOnline = root.TryGetProperty("updateStatus", out var us) && us.ValueKind == JsonValueKind.True,
                RequiredRobloxVersion = root.TryGetProperty("rbxversion", out var rbx) ? (rbx.GetString() ?? "") : "",
                UpdatedDate = root.TryGetProperty("updatedDate", out var ud) ? (ud.GetString() ?? "") : "",
                SuncPercentage = root.TryGetProperty("suncPercentage", out var sunc) ? sunc.GetInt32() : 0,
                UncPercentage = root.TryGetProperty("uncPercentage", out var unc) ? unc.GetInt32() : 0,
                MultiInject = root.TryGetProperty("multiInject", out var mi) && mi.ValueKind == JsonValueKind.True,
                Detected = root.TryGetProperty("detected", out var det) && det.ValueKind == JsonValueKind.True
            };
        }
        catch
        {
            return null;
        }
    }

    public Dictionary<string, string> DiscoverInstalledVersions()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<string>
        {
            ConfigStore.VersionsCacheDir,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "Versions"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Roblox", "Versions"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Roblox", "Versions"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bloxstrap", "Versions"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fishstrap", "Versions")
        };

        foreach (string root in roots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            foreach (string dir in Directory.GetDirectories(root, "version-*"))
            {
                string exe = Path.Combine(dir, "RobloxPlayerBeta.exe");
                if (File.Exists(exe))
                {
                    string hash = Path.GetFileName(dir);
                    if (!map.ContainsKey(hash))
                        map[hash] = dir;
                }
            }
        }
        return map;
    }

    public void RebuildKnownVersions()
    {
        var installed = DiscoverInstalledVersions();
        var merged = new Dictionary<string, WeaoVersionEntry>(StringComparer.OrdinalIgnoreCase);

        void AddOrMerge(WeaoVersionEntry? e)
        {
            if (e == null || string.IsNullOrWhiteSpace(e.VersionHash)) return;
            if (!merged.TryGetValue(e.VersionHash, out var existing))
            {
                existing = new WeaoVersionEntry
                {
                    VersionHash = e.VersionHash,
                    ClientVersion = e.ClientVersion,
                    Date = e.Date,
                    Channel = e.Channel,
                    IsCurrent = e.IsCurrent,
                    IsPast = e.IsPast
                };
                merged[e.VersionHash] = existing;
            }
            if (installed.TryGetValue(e.VersionHash, out var path))
            {
                existing.IsInstalled = true;
                existing.InstalledPath = path;
                e.IsInstalled = true;
                e.InstalledPath = path;
            }
        }

        AddOrMerge(CurrentVersion);
        AddOrMerge(PastVersion);

        if (ExecutorStatus != null && !string.IsNullOrWhiteSpace(ExecutorStatus.RequiredRobloxVersion))
        {
            AddOrMerge(new WeaoVersionEntry
            {
                VersionHash = ExecutorStatus.RequiredRobloxVersion,
                Date = ExecutorStatus.UpdatedDate,
                ClientVersion = $"Target ({ExecutorStatus.Title})"
            });
        }

        foreach (var kv in installed)
        {
            if (!merged.ContainsKey(kv.Key))
            {
                merged[kv.Key] = new WeaoVersionEntry
                {
                    VersionHash = kv.Key,
                    ClientVersion = "Local Cache",
                    Date = Directory.GetCreationTimeUtc(kv.Value).ToString("u"),
                    IsInstalled = true,
                    InstalledPath = kv.Value
                };
            }
        }

        KnownVersions = merged.Values
            .OrderByDescending(v => v.IsCurrent)
            .ThenByDescending(v => v.IsPast)
            .ThenByDescending(v => v.IsInstalled)
            .ToList();
    }

    public string? ResolveVersionExePath(string? preferredHash, bool preferExecutorTarget = false)
    {
        var installed = DiscoverInstalledVersions();
        if (!string.IsNullOrWhiteSpace(preferredHash) && installed.TryGetValue(preferredHash.Trim(), out string? dir))
            return Path.Combine(dir, "RobloxPlayerBeta.exe");

        if (preferExecutorTarget && ExecutorStatus != null && !string.IsNullOrWhiteSpace(ExecutorStatus.RequiredRobloxVersion) &&
            installed.TryGetValue(ExecutorStatus.RequiredRobloxVersion, out string? execTargetDir))
            return Path.Combine(execTargetDir, "RobloxPlayerBeta.exe");

        if (CurrentVersion != null && installed.TryGetValue(CurrentVersion.VersionHash, out string? curDir))
            return Path.Combine(curDir, "RobloxPlayerBeta.exe");

        if (ExecutorStatus != null && !string.IsNullOrWhiteSpace(ExecutorStatus.RequiredRobloxVersion) &&
            installed.TryGetValue(ExecutorStatus.RequiredRobloxVersion, out string? expDir))
            return Path.Combine(expDir, "RobloxPlayerBeta.exe");

        return installed.Values.Select(d => Path.Combine(d, "RobloxPlayerBeta.exe")).FirstOrDefault(File.Exists);
    }

    public async Task<string> DownloadVersionAsync(string versionHash, IProgress<(string status, double percent)>? progress = null, CancellationToken ct = default)
    {
        versionHash = versionHash.Trim();
        if (!versionHash.StartsWith("version-", StringComparison.OrdinalIgnoreCase))
            versionHash = "version-" + versionHash;

        string targetDir = Path.Combine(ConfigStore.VersionsCacheDir, versionHash);
        string exePath = Path.Combine(targetDir, "RobloxPlayerBeta.exe");
        if (File.Exists(exePath))
        {
            progress?.Report(($"Already installed at {targetDir}", 100));
            RebuildKnownVersions();
            return targetDir;
        }

        string tempDir = targetDir + "_downloading";
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        Directory.CreateDirectory(tempDir);

        string? workingHost = null;
        string manifestText = string.Empty;

        foreach (string host in CdnHosts)
        {
            try
            {
                progress?.Report(($"Fetching manifest from {host}...", 2));
                manifestText = await Http.GetStringAsync($"{host}/{versionHash}-rbxPkgManifest.txt", ct);
                if (manifestText.Contains("RobloxApp.zip", StringComparison.OrdinalIgnoreCase))
                {
                    workingHost = host;
                    break;
                }
            }
            catch { }
        }

        if (workingHost == null)
            throw new InvalidOperationException($"Could not fetch WindowsPlayer rbxPkgManifest.txt for {versionHash} from Roblox CDN.");

        var packages = manifestText
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        int completed = 0;
        using var sem = new SemaphoreSlim(4);
        var tasks = packages.Select(async pkg =>
        {
            await sem.WaitAsync(ct);
            try
            {
                byte[] zipBytes = await Http.GetByteArrayAsync($"{workingHost}/{versionHash}-{pkg}", ct);
                string relRoot = WindowsExtractRoots.TryGetValue(pkg, out var mapped) ? mapped : string.Empty;
                string destBase = string.IsNullOrEmpty(relRoot) ? tempDir : Path.Combine(tempDir, relRoot.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(destBase);

                using var ms = new MemoryStream(zipBytes);
                using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                        continue;

                    string cleanEntry = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                    string outFile = Path.GetFullPath(Path.Combine(destBase, cleanEntry));
                    if (!outFile.StartsWith(Path.GetFullPath(tempDir), StringComparison.OrdinalIgnoreCase))
                        continue;

                    Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
                    using var entryStream = entry.Open();
                    using var fs = new FileStream(outFile, FileMode.Create, FileAccess.Write, FileShare.None);
                    await entryStream.CopyToAsync(fs, ct);
                }

                int done = Interlocked.Increment(ref completed);
                double pct = 5.0 + (done / (double)packages.Count) * 93.0;
                progress?.Report(($"Extracted {pkg} ({done}/{packages.Count})", pct));
            }
            finally
            {
                sem.Release();
            }
        });

        await Task.WhenAll(tasks);

        // Write AppSettings.xml (matching rdd.weao.gg)
        await File.WriteAllTextAsync(Path.Combine(tempDir, "AppSettings.xml"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Settings>\n\t<ContentFolder>content</ContentFolder>\n\t<BaseUrl>http://www.roblox.com</BaseUrl>\n</Settings>\n",
            ct);

        if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
        Directory.Move(tempDir, targetDir);

        RebuildKnownVersions();
        StatusRefreshed?.Invoke();
        progress?.Report(($"Installed {versionHash}", 100));
        return targetDir;
    }
}
