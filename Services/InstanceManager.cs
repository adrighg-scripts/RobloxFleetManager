using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using RobloxFleetManager.Controls;
using RobloxFleetManager.Models;
using RobloxFleetManager.Native;

namespace RobloxFleetManager.Services;

public sealed class ScriptExecutionItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string Code { get; init; } = string.Empty;
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;
}

public sealed class ConsoleLogEntry : INotifyPropertyChanged
{
    private readonly Func<string, string> _formatter;
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    public string? AccountId { get; init; }
    public string AccountName { get; init; } = string.Empty;
    public long UserId { get; init; }
    public string Level { get; init; } = "Output";
    public string Text { get; init; } = string.Empty;

    public ConsoleLogEntry(Func<string, string> formatter) => _formatter = formatter;

    public string DisplayText => _formatter(Text);

    public event PropertyChangedEventHandler? PropertyChanged;
    public void NotifyDisplayChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
}

public sealed class WatchdogLogEntry : INotifyPropertyChanged
{
    private readonly Func<string, string> _formatter;
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public string? AccountId { get; init; }
    public string RawMessage { get; init; } = string.Empty;

    public WatchdogLogEntry(string? accountId, string rawMessage, Func<string, string> formatter)
    {
        AccountId = accountId;
        RawMessage = rawMessage;
        _formatter = formatter;
    }

    public string DisplayText => $"[{Timestamp:HH:mm:ss}] {_formatter(RawMessage)}";

    public event PropertyChangedEventHandler? PropertyChanged;
    public void NotifyDisplayChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayText)));
}

public sealed class InstanceManager : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly WeaoRddService _weao;
    private readonly RobloxAuthService _auth;
    private readonly List<nint> _mutexHandles = new();
    private EventWaitHandle? _mutexKeepEvent;
    private readonly SemaphoreSlim _launchGate = new(1, 1);
    private readonly object _versionCopyLock = new();
    private readonly object _instancesSyncLock = new();
    private readonly object _consoleSyncLock = new();
    private readonly object _watchdogSyncLock = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<ScriptExecutionItem>> _scriptQueues = new();
    private readonly ConcurrentDictionary<string, (long placeId, string jobId)> _pendingRejoins = new();
    private DateTime _lastLaunchUtc = DateTime.MinValue;
    private DateTime _lastTrimUtc = DateTime.MinValue;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _sessionFilePath = Path.Combine(ConfigStore.AppDataDir, "active-session.json");
    private readonly object _sessionLock = new();
    public HashSet<string> PreviousSessionDesiredAccountIds { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<InstanceState> Instances { get; } = new();
    public ObservableCollection<ConsoleLogEntry> ConsoleLogs { get; } = new();
    public ObservableCollection<WatchdogLogEntry> WatchdogEvents { get; } = new();

    public string? FocusedAccountId { get; private set; }
    public double TotalRamMb => Instances.Where(i => i.Pid > 0).Sum(i => i.RamMb);
    public double TotalCpuPercent => Instances.Where(i => i.Pid > 0).Sum(i => i.CpuPercent);
    public int RunningCount => Instances.Count(i => i.Pid > 0);

    public event Action<InstanceState>? WindowCaptured;
    public event Action<string?>? FocusChanged;
    public event Action? TelemetryUpdated;
    public event Action? ExecutorAttachNeeded;
    public event Action<InstanceState, string>? AccountReLoginRequired;

    /// <summary>
    /// Supplies the screen-space bounds (x, y, width, height) where parked background
    /// Roblox source windows sit behind MainWindow at full render size (never 258x140!).
    /// </summary>
    public Func<(int x, int y, int w, int h)>? BackgroundSourceBoundsProvider { get; set; }

    public InstanceManager(ConfigStore configStore, WeaoRddService weao, RobloxAuthService auth)
    {
        _configStore = configStore;
        _weao = weao;
        _auth = auth;

        EnableWpfCollectionSync();
        StartExternalMutexHolder();

        LoadPreviousSessionSnapshot();
        SyncAccountsToInstances();
        AdoptExternalProcesses();
        SaveActiveSessionSnapshot();
        Task.Run(TelemetryLoopAsync);
    }

    private void LoadPreviousSessionSnapshot()
    {
        try
        {
            if (!File.Exists(_sessionFilePath)) return;
            var ids = System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_sessionFilePath));
            if (ids != null)
                PreviousSessionDesiredAccountIds = new HashSet<string>(ids.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
        }
        catch { }
    }

    public void SaveActiveSessionSnapshot()
    {
        lock (_sessionLock)
        {
            try
            {
                var ids = Instances
                    .Where(i => i.DesiredRunning && i.AutoRestart)
                    .Select(i => i.AccountId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                File.WriteAllText(_sessionFilePath, System.Text.Json.JsonSerializer.Serialize(ids));
            }
            catch { }
        }
    }

    public void ClearActiveSessionSnapshot()
    {
        lock (_sessionLock)
        {
            try
            {
                PreviousSessionDesiredAccountIds.Clear();
                if (File.Exists(_sessionFilePath))
                    File.Delete(_sessionFilePath);
            }
            catch { }
        }
    }

    private void EnableWpfCollectionSync()
    {
        try
        {
            BindingOperations.EnableCollectionSynchronization(Instances, _instancesSyncLock);
            BindingOperations.EnableCollectionSynchronization(ConsoleLogs, _consoleSyncLock);
            BindingOperations.EnableCollectionSynchronization(WatchdogEvents, _watchdogSyncLock);
        }
        catch { }
    }

    private void StartExternalMutexHolder()
    {
        try
        {
            string? selfExe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(selfExe) && File.Exists(selfExe))
            {
                string readyName = $"Local\\RFM_MutexReady_{Environment.ProcessId}";
                string keepName = $"Local\\RFM_MutexKeep_{Environment.ProcessId}";
                using var readyEv = new EventWaitHandle(false, EventResetMode.ManualReset, readyName);
                _mutexKeepEvent = new EventWaitHandle(false, EventResetMode.ManualReset, keepName);

                var psi = new ProcessStartInfo
                {
                    FileName = selfExe,
                    Arguments = $"--hold-mutex {Environment.ProcessId} {readyName} {keepName}",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                var proc = Process.Start(psi);
                if (proc != null && readyEv.WaitOne(1800))
                    return;
            }
        }
        catch { }

        // Fallback: keep a dedicated non-exiting thread so Win32 mutex thread affinity is preserved
        // and ownership is claimed immediately if an existing lock holder exits.
        var fallbackReady = new ManualResetEventSlim(false);
        var t = new Thread(() =>
        {
            Win32Interop.AcquireMultiRobloxLocks(out nint hMutex, out nint hEvent, out bool ownsMutex);
            if (hMutex != 0) lock (_mutexHandles) _mutexHandles.Add(hMutex);
            if (hEvent != 0) lock (_mutexHandles) _mutexHandles.Add(hEvent);
            EventWaitHandle? ownerMarker = null;

            void MarkOwned()
            {
                ownsMutex = true;
                try
                {
                    ownerMarker ??= new EventWaitHandle(true, EventResetMode.ManualReset, Win32Interop.FleetMutexOwnerMarkerName);
                    ownerMarker.Set();
                }
                catch { }
            }

            if (ownsMutex) MarkOwned();
            fallbackReady.Set();

            while (!_cts.IsCancellationRequested)
            {
                if (!ownsMutex && hMutex != 0)
                {
                    if (Win32Interop.TryAcquireMutexNow(hMutex, 350))
                        MarkOwned();
                }
                else
                {
                    Thread.Sleep(400);
                }
            }

            try { ownerMarker?.Reset(); } catch { }
            ownerMarker?.Dispose();
            if (ownsMutex && hMutex != 0)
            {
                try { Win32Interop.ReleaseMutex(hMutex); } catch { }
            }
        })
        {
            IsBackground = true,
            Name = "RFM_MutexFallbackOwner"
        };
        t.Start();
        fallbackReady.Wait(1000);
    }

    public void KeepInstancesOpenOnExit()
    {
        try { _mutexKeepEvent?.Set(); } catch { }

        var unmuteMap = new Dictionary<int, bool>();
        int idx = 0;
        foreach (var inst in Instances.Where(i => i.Pid > 0).ToList())
        {
            Win32Interop.ApplyBackgroundResourcePolicy(inst.Pid, ecoMode: false, lowerPriority: false);
            unmuteMap[inst.Pid] = false;
            if (inst.Hwnd != 0 && Win32Interop.IsWindow(inst.Hwnd))
                RestoreNormalWindowBounds(inst.Hwnd, idx++, keepIfAlreadyOnScreen: true);
        }
        if (unmuteMap.Count > 0)
            Win32Interop.SyncProcessAudioMutes(unmuteMap);
        SaveActiveSessionSnapshot();
    }

    private void NotifyReLoginRequired(InstanceState inst, string reason)
    {
        RunOnUi(() => AccountReLoginRequired?.Invoke(inst, reason));
    }

    public string FormatCensoredText(string input)
    {
        if (string.IsNullOrEmpty(input) || !_configStore.Config.HideUsernames)
            return input;

        string result = input;
        foreach (var inst in Instances.Where(i => i.HideUsernames && !i.IsNameRevealed && !string.IsNullOrWhiteSpace(i.AccountName))
                                      .OrderByDescending(i => i.AccountName.Length))
        {
            if (result.Contains(inst.AccountName, StringComparison.OrdinalIgnoreCase))
                result = result.Replace(inst.AccountName, inst.CensoredAccountName, StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    public void NotifyLogDisplaysChanged()
    {
        RunOnUi(() =>
        {
            foreach (var entry in WatchdogEvents)
                entry.NotifyDisplayChanged();
            foreach (var entry in ConsoleLogs)
                entry.NotifyDisplayChanged();
        });
    }

    public void ToggleRevealAccountName(string? accountId)
    {
        if (!_configStore.Config.HideUsernames || string.IsNullOrWhiteSpace(accountId)) return;
        var inst = FindByAccountId(accountId);
        if (inst == null) return;
        inst.IsNameRevealed = !inst.IsNameRevealed;
        NotifyLogDisplaysChanged();
    }

    public string GetDisplayAccountName(string accountId)
    {
        var inst = FindByAccountId(accountId);
        if (inst != null) return inst.VisibleAccountName;
        var acc = _configStore.Config.Accounts.FirstOrDefault(a => a.Id == accountId);
        if (acc == null) return "Account";
        if (_configStore.Config.HideUsernames)
            return new string('•', Math.Clamp(string.IsNullOrEmpty(acc.Username) ? 8 : acc.Username.Length, 6, 12));
        return acc.Username;
    }

    public void AddWatchdogLog(string message, string? accountId = null)
    {
        if (string.IsNullOrWhiteSpace(accountId) && !string.IsNullOrWhiteSpace(message))
        {
            accountId = Instances.FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.AccountName) &&
                message.Contains(i.AccountName, StringComparison.OrdinalIgnoreCase))?.AccountId;
        }
        try
        {
            string logPath = Path.Combine(ConfigStore.LogsDir, "watchdog.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch { }
        RunOnUi(() =>
        {
            lock (_watchdogSyncLock)
            {
                WatchdogEvents.Insert(0, new WatchdogLogEntry(accountId, message, FormatCensoredText));
                while (WatchdogEvents.Count > 300) WatchdogEvents.RemoveAt(WatchdogEvents.Count - 1);
            }
        });
    }

    public void AddConsoleLog(long userId, string username, string level, string text)
    {
        var matchedInst = (userId > 0 ? FindByUserId(userId) : null)
                          ?? (!string.IsNullOrWhiteSpace(username) ? FindByAccountName(username) : null);
        string? accountId = matchedInst?.AccountId;
        if (matchedInst != null && RobloxAuthService.IsExpiredTokenMessage(text))
        {
            matchedInst.LastErrorCode = text;
        }
        RunOnUi(() =>
        {
            lock (_consoleSyncLock)
            {
                ConsoleLogs.Add(new ConsoleLogEntry(FormatCensoredText)
                {
                    AccountId = accountId,
                    UserId = userId,
                    AccountName = username,
                    Level = level,
                    Text = text
                });
                while (ConsoleLogs.Count > 500) ConsoleLogs.RemoveAt(0);
            }
        });
    }

    public void SyncAccountsToInstances()
    {
        RunOnUi(() =>
        {
            lock (_instancesSyncLock)
            {
                var accounts = _configStore.Config.Accounts;
                var ids = accounts.Select(a => a.Id).ToHashSet();

                for (int i = Instances.Count - 1; i >= 0; i--)
                {
                    if (!ids.Contains(Instances[i].AccountId))
                        Instances.RemoveAt(i);
                }

                foreach (var acc in accounts)
                {
                    var inst = Instances.FirstOrDefault(x => x.AccountId == acc.Id);
                    if (inst == null)
                    {
                        inst = new InstanceState
                        {
                            AccountId = acc.Id,
                            AccountName = string.IsNullOrWhiteSpace(acc.Username) ? acc.Id : acc.Username,
                            Alias = acc.Alias,
                            Description = acc.Description,
                            HideUsernames = _configStore.Config.HideUsernames,
                            UserId = acc.UserId,
                            ExecutorMode = acc.ExecutorMode,
                            GroupName = acc.GroupName,
                            AlwaysNormalMode = acc.AlwaysNormalMode,
                            GroupNormalMode = IsGroupNormalMode(acc.GroupName),
                            AutoRestart = acc.AutoRestart,
                            PlaceId = acc.TargetPlaceId > 0 ? acc.TargetPlaceId : _configStore.Config.DefaultPlaceId
                        };
                        Instances.Add(inst);
                    }
                    else
                    {
                        inst.AccountName = string.IsNullOrWhiteSpace(acc.Username) ? acc.Id : acc.Username;
                        inst.Alias = acc.Alias;
                        inst.Description = acc.Description;
                        inst.HideUsernames = _configStore.Config.HideUsernames;
                        inst.UserId = acc.UserId;
                        inst.ExecutorMode = acc.ExecutorMode;
                        inst.GroupName = acc.GroupName;
                        inst.AlwaysNormalMode = acc.AlwaysNormalMode;
                        inst.GroupNormalMode = IsGroupNormalMode(acc.GroupName);
                        inst.AutoRestart = acc.AutoRestart;
                        if (inst.Pid == 0)
                            inst.PlaceId = acc.TargetPlaceId > 0 ? acc.TargetPlaceId : _configStore.Config.DefaultPlaceId;
                        inst.RefreshModeBadges();
                    }
                }
            }
        });
    }

    public bool IsGroupNormalMode(string? groupName)
    {
        string clean = string.IsNullOrWhiteSpace(groupName) ? "Default" : groupName.Trim();
        return _configStore.Config.NormalModeGroups.Contains(clean, StringComparer.OrdinalIgnoreCase);
    }

    public bool IsAccountAlwaysNormal(AccountConfig acc)
        => acc.AlwaysNormalMode || IsGroupNormalMode(acc.GroupName);

    public async Task<RobloxCookieInfo> ValidateAccountCookieAsync(string accountId, CancellationToken ct = default)
    {
        var acc = _configStore.Config.Accounts.FirstOrDefault(a => a.Id == accountId);
        if (acc == null) return new RobloxCookieInfo(false, 0, "", "", "Account not found");
        string plainCookie = DpapiHelper.UnprotectString(acc.EncryptedCookie);
        if (string.IsNullOrWhiteSpace(plainCookie))
            return new RobloxCookieInfo(false, 0, "", "", "Missing .ROBLOSECURITY cookie");
        return await _auth.ValidateCookieAsync(plainCookie, ct);
    }

    public InstanceState? FindByPid(int pid) => Instances.FirstOrDefault(i => i.Pid == pid && pid > 0);
    public InstanceState? FindByUserId(long userId) => Instances.FirstOrDefault(i => i.UserId == userId && userId > 0);
    public InstanceState? FindByAccountId(string id) => Instances.FirstOrDefault(i => i.AccountId == id);
    public InstanceState? FindByAccountName(string name) =>
        Instances.FirstOrDefault(i => i.AccountName.Equals(name, StringComparison.OrdinalIgnoreCase));

    public Task<bool> LaunchAccountAsync(string accountId, bool markDesired = true, CancellationToken ct = default)
        => LaunchAccountAsync(accountId, overridePlaceId: 0, overrideJobId: null, followUserId: 0, markDesired: markDesired, ct: ct);

    public async Task<bool> LaunchAccountAsync(
        string accountId,
        long overridePlaceId,
        string? overrideJobId,
        long followUserId = 0,
        bool markDesired = true,
        CancellationToken ct = default)
    {
        var acc = _configStore.Config.Accounts.FirstOrDefault(a => a.Id == accountId);
        var inst = FindByAccountId(accountId);
        if (acc == null || inst == null) return false;

        if (markDesired)
        {
            inst.DesiredRunning = acc.AutoRestart && !IsAccountAlwaysNormal(acc);
            SaveActiveSessionSnapshot();
        }

        if (!acc.IsCleanIsolated)
        {
            if (_configStore.Config.AutoDeployPotassiumBridge)
            {
                try
                {
                    if (_configStore.Config.ExecutorProfiles.Count == 0 ||
                        string.IsNullOrWhiteSpace(_configStore.Config.PotassiumAutoexecPath))
                    {
                        ExecutorDiscoveryService.InitializeAndDiscover(_configStore.Config);
                    }
                    PotassiumBridgeDeployer.DeployBridgeScript(_configStore.Config);
                }
                catch { }
            }
            if (_configStore.Config.AutoStartPotassiumHidden)
                ExecutorAttachNeeded?.Invoke();
            if (Instances.Any(i => i.Pid > 0 && i.IsCleanIsolated))
                AddWatchdogLog($"Notice: Launching Executor-Allowed '{inst.AccountName}' while CLEAN account(s) are running.");
        }
        else if (_configStore.Config.StrictCleanBlockExecutorLaunch)
        {
            // Give recently launched Executor-Allowed accounts a brief window to finish attaching before stopping executor
            var waitDeadline = DateTime.UtcNow.AddSeconds(14);
            while (!ct.IsCancellationRequested && DateTime.UtcNow < waitDeadline)
            {
                bool pendingAttach = Instances.Any(i =>
                    i.Pid > 0 && !i.IsCleanIsolated && !i.ExecutorConnected &&
                    i.StartedAtUtc.HasValue && (DateTime.UtcNow - i.StartedAtUtc.Value).TotalSeconds < 14);
                if (!pendingAttach) break;
                inst.Status = InstanceRunStatus.Queued;
                inst.StatusDetail = "Waiting Allowed attach before Clean Guard...";
                await Task.Delay(500, ct);
            }

            int killedExec = StopRunningExecutorProcesses();
            if (killedExec > 0)
            {
                string execTitle = ExecutorDiscoveryService.GetActiveProfile(_configStore.Config)?.Name ?? "Executor";
                AddWatchdogLog($"Strict Clean Guard: Closed {execTitle} ({killedExec} proc) before launching CLEAN '{inst.AccountName}' so it cannot attach.");
            }
        }

        if (inst.Pid > 0)
        {
            try
            {
                using var p = Process.GetProcessById(inst.Pid);
                if (!p.HasExited) return true;
            }
            catch { }
        }

        string desiredVersion = !string.IsNullOrWhiteSpace(acc.PinnedVersion)
            ? acc.PinnedVersion
            : _configStore.Config.GlobalRobloxVersion;

        string? exePath = _weao.ResolveVersionExePath(desiredVersion, preferExecutorTarget: !acc.IsCleanIsolated);
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            inst.Status = InstanceRunStatus.Error;
            inst.StatusDetail = $"Missing Roblox build ({desiredVersion})";
            AddWatchdogLog($"{inst.AccountName}: Missing executable for version '{desiredVersion}'.");
            return false;
        }

        // Mirror external Roblox version dirs into Fleet's cache WITHOUT RobloxPlayerInstaller.exe
        // so Roblox's UpdateController cannot force-update, overwrite, or crash running builds
        exePath = PrepareUpdaterFreeVersionExe(exePath);

        string resolvedVersion = Path.GetFileName(Path.GetDirectoryName(exePath)!) ?? "unknown";
        inst.RobloxVersion = resolvedVersion;

        // Enforce strict staggered launch cooldown to prevent CPU/RAM spikes
        await _launchGate.WaitAsync(ct);
        try
        {
            int staggerSec = Math.Max(0, _configStore.Config.StaggerLaunchSeconds);
            var elapsed = DateTime.UtcNow - _lastLaunchUtc;
            if (elapsed < TimeSpan.FromSeconds(staggerSec))
            {
                inst.Status = InstanceRunStatus.Queued;
                inst.StatusDetail = $"Stagger wait ({(int)Math.Ceiling(staggerSec - elapsed.TotalSeconds)}s)";
                await Task.Delay(TimeSpan.FromSeconds(staggerSec) - elapsed, ct);
            }

            inst.Status = InstanceRunStatus.Starting;
            inst.StatusDetail = "Fetching auth ticket...";

            string plainCookie = DpapiHelper.UnprotectString(acc.EncryptedCookie);
            if (string.IsNullOrWhiteSpace(plainCookie))
            {
                inst.DesiredRunning = false;
                inst.Status = InstanceRunStatus.Error;
                inst.StatusDetail = "Missing cookie — Re-Login required";
                AddWatchdogLog($"⛔ {inst.AccountName}: Missing .ROBLOSECURITY cookie — Auto-Restart stopped.", inst.AccountId);
                NotifyReLoginRequired(inst, "Missing .ROBLOSECURITY cookie — Re-Login required");
                return false;
            }

            long placeId = overridePlaceId > 0
                ? overridePlaceId
                : (acc.TargetPlaceId > 0 ? acc.TargetPlaceId : _configStore.Config.DefaultPlaceId);
            string? jobId = !string.IsNullOrWhiteSpace(overrideJobId)
                ? overrideJobId
                : (!string.IsNullOrWhiteSpace(acc.TargetJobId)
                    ? acc.TargetJobId
                    : (acc.TargetPlaceId <= 0 ? _configStore.Config.LastJoinJobId : string.Empty));
            if (placeId <= 0 && followUserId <= 0)
            {
                inst.Status = InstanceRunStatus.Error;
                inst.StatusDetail = "No PlaceId or FollowUser configured";
                return false;
            }

            bool launchNormal = IsAccountAlwaysNormal(acc);
            inst.IsNormalWindow = launchNormal;

            long trackerId = Random.Shared.NextInt64(10_000_000_000L, 99_999_999_999L);
            string launcherUrl = RobloxAuthService.BuildPlaceLauncherUrl(placeId, acc.PrivateServerUrl, jobId, followUserId, trackerId);
            string ticket = await _auth.FetchAuthTicketAsync(plainCookie, ct);
            long launchTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string args = $"--app -t {ticket} -j \"{launcherUrl}\" -b {trackerId} --launchtime={launchTimeMs} --rloc en_us --gloc en_us";

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                WorkingDirectory = Path.GetDirectoryName(exePath)!,
                UseShellExecute = false
            };

            var proc = Process.Start(psi);
            _lastLaunchUtc = DateTime.UtcNow;

            if (proc == null)
            {
                inst.Status = InstanceRunStatus.Error;
                inst.StatusDetail = "Failed to spawn RobloxPlayerBeta.exe";
                return false;
            }

            Win32Interop.ApplyBackgroundResourcePolicy(proc.Id, ecoMode: false, lowerPriority: false);
            try { proc.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }

            inst.Pid = proc.Id;
            inst.ConsecutiveLaunchFailures = 0;
            inst.PlaceId = placeId;
            inst.StartedAtUtc = DateTime.UtcNow;
            inst.JoinStartedUtc = DateTime.UtcNow;
            inst.LastHeartbeatUtc = null;
            inst.HomeWarningSinceUtc = null;
            inst.OutageDetectedUtc = null;
            inst.IsInGameReported = false;
            inst.SoftReconnectAttempted = false;
            inst.LastErrorCode = string.Empty;
            inst.LogFilePath = string.Empty;
            inst.LogReadOffset = 0;
            inst.Status = InstanceRunStatus.Joining;
            inst.StatusDetail = $"Joining {placeId} (PID {proc.Id})";

            AddWatchdogLog($"Started {inst.AccountName} (PID {proc.Id}, {resolvedVersion}, {(acc.IsCleanIsolated ? "CLEAN" : "Executor")}{(launchNormal ? ", NORMAL" : "")}) -> Place {placeId}");

            // Capture HWND cleanly & embed directly inside the app unless launched as a Normal standalone window
            _ = Task.Run(() => CaptureAndEmbedWindowAsync(inst, proc.Id, _cts.Token));
            return true;
        }
        catch (RobloxTokenExpiredException tex)
        {
            inst.DesiredRunning = false;
            inst.Status = InstanceRunStatus.Error;
            inst.StatusDetail = "Expired token — Re-Login required";
            AddWatchdogLog($"⛔ {inst.AccountName}: {tex.Message} — Auto-Restart stopped until Re-Login.", inst.AccountId);
            NotifyReLoginRequired(inst, tex.Message);
            return false;
        }
        catch (Exception ex)
        {
            inst.ConsecutiveLaunchFailures++;
            bool tokenErr = RobloxAuthService.IsExpiredTokenMessage(ex.Message);
            if (tokenErr || inst.ConsecutiveLaunchFailures >= 4)
            {
                inst.DesiredRunning = false;
                inst.Status = InstanceRunStatus.Error;
                inst.StatusDetail = tokenErr
                    ? "Expired token — Re-Login required"
                    : $"Stopped after {inst.ConsecutiveLaunchFailures} launch failures";
                AddWatchdogLog($"⛔ {inst.AccountName} launch stopped ({ex.Message}) — Auto-Restart paused.", inst.AccountId);
                if (tokenErr)
                    NotifyReLoginRequired(inst, ex.Message);
            }
            else
            {
                inst.Status = InstanceRunStatus.Error;
                inst.StatusDetail = ex.Message;
                AddWatchdogLog($"{inst.AccountName} launch failed: {ex.Message}");
            }
            return false;
        }
        finally
        {
            _launchGate.Release();
        }
    }

    private string PrepareUpdaterFreeVersionExe(string sourceExePath)
    {
        lock (_versionCopyLock)
        {
            try
            {
                string? srcDir = Path.GetDirectoryName(sourceExePath);
                if (string.IsNullOrWhiteSpace(srcDir)) return sourceExePath;

                string hash = Path.GetFileName(srcDir);
                string cacheDir = Path.Combine(ConfigStore.VersionsCacheDir, hash);
                string cacheExe = Path.Combine(cacheDir, "RobloxPlayerBeta.exe");

                if (!srcDir.Equals(cacheDir, StringComparison.OrdinalIgnoreCase) && !File.Exists(cacheExe))
                {
                    string tempDir = cacheDir + "_copying";
                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                    CopyDirectoryWithoutInstaller(srcDir, tempDir);
                    if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, true);
                    Directory.Move(tempDir, cacheDir);
                }

                // Ensure updater & denied local ClientSettings never exist inside Fleet's isolated version folder
                string strayInstaller = Path.Combine(cacheDir, "RobloxPlayerInstaller.exe");
                if (File.Exists(strayInstaller))
                    try { File.Delete(strayInstaller); } catch { }

                if (File.Exists(cacheExe))
                    return cacheExe;
            }
            catch { }
        }
        return sourceExePath;
    }

    private static void CopyDirectoryWithoutInstaller(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string name = Path.GetFileName(file);
            if (name.Equals("RobloxPlayerInstaller.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("RobloxPlayerLauncher.exe", StringComparison.OrdinalIgnoreCase))
                continue;
            File.Copy(file, Path.Combine(targetDir, name), overwrite: true);
        }
        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            string name = Path.GetFileName(subDir);
            if (name.Equals("ClientSettings", StringComparison.OrdinalIgnoreCase))
                continue;
            CopyDirectoryWithoutInstaller(subDir, Path.Combine(targetDir, name));
        }
    }

    private async Task CaptureAndEmbedWindowAsync(InstanceState inst, int pid, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        int w = Math.Clamp(_configStore.Config.SourceRenderWidth, 640, 1920);
        int h = Math.Clamp(_configStore.Config.SourceRenderHeight, 360, 1080);
        int tries = 0;

        while (!ct.IsCancellationRequested && DateTime.UtcNow < deadline && inst.Pid == pid)
        {
            nint hwnd = Win32Interop.FindMainRobloxWindow(pid);
            if (hwnd != 0)
            {
                inst.Hwnd = hwnd;
                bool useToolStyle = inst.IsCleanIsolated || inst.ExecutorConnected;
                // Snap completely offscreen only for managed background windows
                if (FocusedAccountId != inst.AccountId && !inst.IsNormalWindow)
                    Win32Interop.SnapOffscreenImmediate(hwnd, w, h, setToolWindow: useToolStyle);

                RunOnUi(() =>
                {
                    if (inst.IsNormalWindow)
                    {
                        RestoreNormalWindowBounds(hwnd, 0, keepIfAlreadyOnScreen: true);
                        Win32Interop.ApplyBackgroundResourcePolicy(inst.Pid, ecoMode: false, lowerPriority: false);
                    }
                    else if (FocusedAccountId != inst.AccountId)
                    {
                        ParkBehindApp(hwnd, useToolStyle);
                    }

                    WindowCaptured?.Invoke(inst);
                });
                SyncAllProcessAudio();

                // Keep guarding managed windows for 8s in case Roblox repositions/recreates its window after splash
                var guardUntil = DateTime.UtcNow.AddSeconds(8);
                while (!ct.IsCancellationRequested && DateTime.UtcNow < guardUntil && inst.Pid == pid)
                {
                    if (!inst.IsNormalWindow && FocusedAccountId != inst.AccountId)
                    {
                        bool toolNow = inst.IsCleanIsolated || inst.ExecutorConnected;
                        var bounds = BackgroundSourceBoundsProvider?.Invoke() ?? (-16000, -16000, w, h);
                        RunOnUi(() => Win32Interop.ParkStrayWindowsForProcess(
                            pid, bounds.x, bounds.y, bounds.w, bounds.h,
                            _configStore.Config.HideTaskbarButtons, setToolWindow: toolNow));
                    }
                    await Task.Delay(150, ct);
                }
                return;
            }
            tries++;
            await Task.Delay(tries < 250 ? 30 : 250, ct);
        }
    }

    public void ParkBehindApp(nint hwnd, bool setToolWindow = true)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return;
        int w = Math.Clamp(_configStore.Config.SourceRenderWidth, 640, 1920);
        int h = Math.Clamp(_configStore.Config.SourceRenderHeight, 360, 1080);
        var bounds = BackgroundSourceBoundsProvider?.Invoke() ?? (-16000, -16000, w, h);
        Win32Interop.PositionAsBackgroundSource(
            hwnd, bounds.x, bounds.y, bounds.w, bounds.h,
            _configStore.Config.HideTaskbarButtons, setToolWindow);
    }

    private static void RestoreNormalWindowBounds(nint hwnd, int cascadeIndex, bool keepIfAlreadyOnScreen)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return;
        var wa = Win32Interop.GetPrimaryWorkArea();
        int workW = Math.Max(800, wa.Right - wa.Left);
        int workH = Math.Max(600, wa.Bottom - wa.Top);
        int targetW = Math.Min(1280, Math.Max(720, (int)(workW * 0.72)));
        int targetH = Math.Min(720, Math.Max(480, (int)(workH * 0.72)));
        int step = (cascadeIndex % 6) * 32;
        int x = wa.Left + Math.Max(20, (workW - targetW) / 2 - 40 + step);
        int y = wa.Top + Math.Max(20, (workH - targetH) / 2 - 40 + step);
        if (x + targetW > wa.Right) x = wa.Left + 24;
        if (y + targetH > wa.Bottom) y = wa.Top + 24;
        Win32Interop.RestoreAppWindow(hwnd, x, y, targetW, targetH, keepIfAlreadyOnScreen);
    }

    public void SetInstanceNormalWindow(string accountId, bool normalWindow, int cascadeIndex = 0)
    {
        var inst = FindByAccountId(accountId);
        if (inst == null) return;

        bool wasFocused = FocusedAccountId == accountId;
        inst.IsNormalWindow = normalWindow;

        if (normalWindow)
        {
            // Popped-out Normal windows are actively controlled by the user: never auto-restart or yank back to default PlaceId
            inst.DesiredRunning = false;
            if (wasFocused)
            {
                FocusedAccountId = null;
                inst.IsFocused = false;
                RunOnUi(() => FocusChanged?.Invoke(null));
            }
            if (inst.Pid > 0)
                Win32Interop.ApplyBackgroundResourcePolicy(inst.Pid, ecoMode: false, lowerPriority: false);

            RunOnUi(() =>
            {
                if (inst.Hwnd != 0 && Win32Interop.IsWindow(inst.Hwnd))
                    RestoreNormalWindowBounds(inst.Hwnd, cascadeIndex, keepIfAlreadyOnScreen: true);
            });
            AddWatchdogLog($"{inst.AccountName}: Switched to Normal standalone window mode.");
        }
        else
        {
            if (inst.Pid > 0) inst.DesiredRunning = true;
            RunOnUi(() =>
            {
                if (inst.Hwnd != 0 && Win32Interop.IsWindow(inst.Hwnd) && FocusedAccountId != inst.AccountId)
                    ParkBehindApp(inst.Hwnd);
            });
            if (inst.Pid > 0 && !inst.IsFocused)
            {
                double uptimeSec = inst.StartedAtUtc.HasValue ? (DateTime.UtcNow - inst.StartedAtUtc.Value).TotalSeconds : 0;
                if (uptimeSec >= 25)
                {
                    Win32Interop.ApplyBackgroundResourcePolicy(
                        inst.Pid,
                        _configStore.Config.EnableEcoQoS,
                        _configStore.Config.LowerBackgroundPriority);
                }
            }
            AddWatchdogLog($"{inst.AccountName}: Re-embedded into Fleet managed viewport.");
        }
        SyncAllProcessAudio();
    }

    public void SyncAllProcessAudio()
    {
        bool muteBg = _configStore.Config.MuteBackgroundAudio;
        var map = new Dictionary<int, bool>();
        foreach (var inst in Instances.ToList())
        {
            if (inst.Pid <= 0) continue;
            bool shouldHear = inst.IsNormalWindow || (FocusedAccountId == inst.AccountId);
            map[inst.Pid] = muteBg && !shouldHear;
        }
        if (map.Count > 0)
            _ = Task.Run(() => Win32Interop.SyncProcessAudioMutes(map));
    }

    public void KillInstance(string accountId, bool clearDesired = true, string reason = "Manual stop")
    {
        var inst = FindByAccountId(accountId);
        if (inst == null) return;

        if (clearDesired)
        {
            inst.DesiredRunning = false;
            SaveActiveSessionSnapshot();
        }
        if (FocusedAccountId == accountId) FocusInstance(null);

        if (inst.Pid > 0)
        {
            try
            {
                using var proc = Process.GetProcessById(inst.Pid);
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(2000);
                }
            }
            catch { }
        }

        ResetStoppedState(inst, reason);
    }

    public async Task RestartInstanceAsync(string accountId, string reason = "Restarted")
    {
        var inst = FindByAccountId(accountId);
        if (inst == null) return;

        DateTime now = DateTime.UtcNow;
        bool quickDeath = inst.StartedAtUtc.HasValue && (now - inst.StartedAtUtc.Value).TotalSeconds < 40;
        bool isExpiredTokenErr = RobloxAuthService.IsExpiredTokenMessage(reason) || RobloxAuthService.IsExpiredTokenMessage(inst.LastErrorCode);
        if (isExpiredTokenErr)
        {
            var info = await ValidateAccountCookieAsync(accountId);
            if (!info.Valid)
            {
                KillInstance(accountId, clearDesired: true, reason: "Expired token — Re-Login required");
                inst.Status = InstanceRunStatus.Error;
                inst.StatusDetail = "Expired token — Re-Login required";
                AddWatchdogLog($"⛔ {inst.AccountName}: Expired token ({reason}) — Auto-Restart stopped. Please re-login.", inst.AccountId);
                NotifyReLoginRequired(inst, $"Expired token ({reason})");
                return;
            }
            if (inst.RapidFailureWindowStartUtc.HasValue && (now - inst.RapidFailureWindowStartUtc.Value).TotalSeconds < 180 && inst.RapidFailureCount >= 3)
            {
                KillInstance(accountId, clearDesired: true, reason: "Ticket expired repeatedly — paused");
                inst.Status = InstanceRunStatus.Error;
                inst.StatusDetail = "Launch ticket expired repeatedly";
                AddWatchdogLog($"⛔ {inst.AccountName}: Auth ticket expired 3x in a row (cookie ok) — Auto-Restart paused.", inst.AccountId);
                return;
            }
            inst.LastErrorCode = string.Empty;
        }

        bool isKickOrDisconnect = reason.Contains("Disconnect", StringComparison.OrdinalIgnoreCase) ||
                                  reason.Contains("another device", StringComparison.OrdinalIgnoreCase) ||
                                  reason.Contains("different device", StringComparison.OrdinalIgnoreCase) ||
                                  reason.Contains("273", StringComparison.OrdinalIgnoreCase) ||
                                  reason.Contains("277", StringComparison.OrdinalIgnoreCase) ||
                                  reason.Contains("267", StringComparison.OrdinalIgnoreCase) ||
                                  reason.Contains("Kick", StringComparison.OrdinalIgnoreCase);

        if ((quickDeath || inst.Pid <= 0) && !isKickOrDisconnect)
        {
            if (!inst.RapidFailureWindowStartUtc.HasValue || (now - inst.RapidFailureWindowStartUtc.Value).TotalSeconds > 150)
            {
                inst.RapidFailureWindowStartUtc = now;
                inst.RapidFailureCount = 1;
            }
            else
            {
                inst.RapidFailureCount++;
            }

            if (inst.RapidFailureCount >= 5)
            {
                var info = await ValidateAccountCookieAsync(accountId);
                KillInstance(accountId, clearDesired: true, reason: info.Valid ? "Repeated startup crash — paused" : "Expired token — Re-Login required");
                inst.Status = InstanceRunStatus.Error;
                inst.StatusDetail = info.Valid ? "Repeated crash loop stopped" : "Expired token — Re-Login required";
                AddWatchdogLog($"⛔ {inst.AccountName}: Stopped after {inst.RapidFailureCount} rapid crashes/failures ({inst.StatusDetail}).", inst.AccountId);
                if (!info.Valid)
                    NotifyReLoginRequired(inst, "Cookie invalid after repeated failures");
                return;
            }
        }
        else
        {
            inst.RapidFailureCount = 0;
            inst.RapidFailureWindowStartUtc = null;
        }

        inst.Status = InstanceRunStatus.Restarting;
        inst.StatusDetail = reason;
        inst.RestartCount++;
        AddWatchdogLog($"Restarting {inst.AccountName} (PID {inst.Pid}) -> {reason}");

        KillInstance(accountId, clearDesired: false, reason: reason);
        int cooldownSec = isExpiredTokenErr ? 1 : Math.Clamp(_configStore.Config.RestartCooldownSeconds, 1, 30);
        await Task.Delay(TimeSpan.FromSeconds(cooldownSec));
        await LaunchAccountAsync(accountId, markDesired: true);
    }

    public void FocusInstance(string? accountId)
    {
        var target = string.IsNullOrWhiteSpace(accountId) ? null : FindByAccountId(accountId);
        if (target != null && target.IsNormalWindow)
        {
            if (target.Pid > 0)
                Win32Interop.ApplyBackgroundResourcePolicy(target.Pid, ecoMode: false, lowerPriority: false);
            if (target.Hwnd != 0 && Win32Interop.IsWindow(target.Hwnd))
                RunOnUi(() => Win32Interop.BringWindowToFront(target.Hwnd));
            SyncAllProcessAudio();
            return;
        }

        FocusedAccountId = accountId;
        DateTime now = DateTime.UtcNow;
        foreach (var inst in Instances)
        {
            bool focused = (inst.AccountId == accountId);
            inst.IsFocused = focused;
            if (inst.Pid > 0)
            {
                double uptimeSec = inst.StartedAtUtc.HasValue ? (now - inst.StartedAtUtc.Value).TotalSeconds : 0;
                if (focused || inst.IsNormalWindow || uptimeSec >= 25)
                {
                    bool unthrottled = focused || inst.IsNormalWindow;
                    Win32Interop.ApplyBackgroundResourcePolicy(
                        inst.Pid,
                        !unthrottled && _configStore.Config.EnableEcoQoS,
                        !unthrottled && _configStore.Config.LowerBackgroundPriority);
                }
            }
        }
        SyncAllProcessAudio();
        RunOnUi(() => FocusChanged?.Invoke(accountId));
    }

    public int StopRunningExecutorProcesses()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var active = ExecutorDiscoveryService.GetActiveProfile(_configStore.Config);
        if (active != null && !string.IsNullOrWhiteSpace(active.EffectiveProcessName))
            names.Add(active.EffectiveProcessName);
        foreach (var p in _configStore.Config.ExecutorProfiles)
        {
            if (!string.IsNullOrWhiteSpace(p.EffectiveProcessName))
                names.Add(p.EffectiveProcessName);
        }
        if (names.Count == 0) names.Add("Potassium");

        int killed = 0;
        foreach (string procName in names)
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(procName))
                {
                    try
                    {
                        if (!proc.HasExited)
                        {
                            proc.Kill(entireProcessTree: true);
                            proc.WaitForExit(1500);
                            killed++;
                        }
                    }
                    catch { }
                    finally { proc.Dispose(); }
                }
            }
            catch { }
        }
        return killed;
    }

    public bool EnqueueScriptForAccount(string accountId, string luaCode, out string reason)
    {
        var inst = FindByAccountId(accountId);
        if (inst == null)
        {
            reason = "Account not found.";
            return false;
        }
        if (inst.IsCleanIsolated)
        {
            reason = $"Blocked: '{inst.VisibleAccountName}' is marked Clean / Never Touch Executor.";
            return false;
        }
        if (inst.Pid <= 0)
        {
            reason = $"Account '{inst.VisibleAccountName}' is not running.";
            return false;
        }

        string key = inst.UserId > 0 ? inst.UserId.ToString() : inst.AccountId;
        var q = _scriptQueues.GetOrAdd(key, _ => new ConcurrentQueue<ScriptExecutionItem>());
        q.Enqueue(new ScriptExecutionItem { Code = luaCode });
        reason = "Queued for execution on next heartbeat.";
        return true;
    }

    public int EnqueueScriptForAllAllowed(string luaCode)
    {
        int count = 0;
        foreach (var inst in Instances)
        {
            if (inst.Pid > 0 && !inst.IsCleanIsolated)
            {
                if (EnqueueScriptForAccount(inst.AccountId, luaCode, out _))
                    count++;
            }
        }
        return count;
    }

    public List<ScriptExecutionItem> DrainScriptsForUser(long userId)
    {
        var list = new List<ScriptExecutionItem>();
        if (userId <= 0) return list;
        if (_scriptQueues.TryGetValue(userId.ToString(), out var q))
        {
            while (q.TryDequeue(out var item)) list.Add(item);
        }
        return list;
    }

    public void QueueSoftRejoin(string accountId, long placeId, string jobId = "")
    {
        var inst = FindByAccountId(accountId);
        if (inst == null || inst.IsCleanIsolated || inst.UserId <= 0) return;
        inst.SoftReconnectAttempted = true;
        _pendingRejoins[inst.UserId.ToString()] = (placeId, jobId);
    }

    public (long placeId, string jobId)? TakePendingRejoin(long userId)
    {
        if (userId > 0 && _pendingRejoins.TryRemove(userId.ToString(), out var target))
            return target;
        return null;
    }

    private static readonly string RobloxLogsDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "logs");

    public void AdoptExternalProcesses()
    {
        if (!_configStore.Config.AdoptExistingRobloxOnStartup)
            return;

        try
        {
            var running = Process.GetProcessesByName("RobloxPlayerBeta");
            if (running.Length == 0 || !Directory.Exists(RobloxLogsDir))
            {
                foreach (var p in running) p.Dispose();
                return;
            }

            var logFiles = Directory.GetFiles(RobloxLogsDir, "*Player*.log")
                .Where(f => !f.Contains("CrashHandler", StringComparison.OrdinalIgnoreCase))
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(40)
                .ToList();

            var usedLogs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int adoptedCount = 0;

            foreach (var p in running)
            {
                try
                {
                    if (p.HasExited || Instances.Any(i => i.Pid == p.Id)) continue;

                    DateTime procStartUtc;
                    try { procStartUtc = p.StartTime.ToUniversalTime(); }
                    catch { procStartUtc = DateTime.UtcNow; }

                    FileInfo? bestLog = null;
                    double bestDelta = double.MaxValue;
                    foreach (var fi in logFiles)
                    {
                        if (usedLogs.Contains(fi.FullName)) continue;
                        DateTime logStartUtc = TryParseRobloxLogStartUtc(fi.Name) ?? fi.CreationTimeUtc;
                        double delta = Math.Abs((logStartUtc - procStartUtc).TotalSeconds);
                        if (delta < bestDelta && delta <= 45)
                        {
                            bestDelta = delta;
                            bestLog = fi;
                        }
                    }

                    if (bestLog == null) continue;
                    if (!TryParseAdoptedLogInfo(bestLog.FullName, out long uid, out long placeId, out bool isInGame, out bool hasIssue, out long endOffset))
                        continue;

                    var inst = uid > 0 ? FindByUserId(uid) : null;
                    if (inst == null || inst.Pid > 0) continue;

                    var acc = _configStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
                    if (acc == null) continue;

                    usedLogs.Add(bestLog.FullName);
                    string? exe = Win32Interop.TryGetProcessCommandLine(p.Id);
                    string ver = exe != null ? (Path.GetFileName(Path.GetDirectoryName(exe)!) ?? "-") : "-";

                    BindAdoptedProcess(inst, acc, p.Id, procStartUtc, ver, bestLog.FullName, endOffset, placeId, isInGame, hasIssue);
                    adoptedCount++;
                }
                catch { }
                finally { p.Dispose(); }
            }

            if (adoptedCount > 0)
                AddWatchdogLog($"Adopted {adoptedCount} open Roblox window(s) on startup.");
        }
        catch { }
    }

    public bool TryBindExternalProcessForInstance(InstanceState inst)
    {
        if (!_configStore.Config.AdoptExistingRobloxOnStartup || inst.Pid > 0 || inst.UserId <= 0)
            return false;

        try
        {
            var running = Process.GetProcessesByName("RobloxPlayerBeta");
            if (running.Length == 0 || !Directory.Exists(RobloxLogsDir))
            {
                foreach (var p in running) p.Dispose();
                return false;
            }

            var logFiles = Directory.GetFiles(RobloxLogsDir, "*Player*.log")
                .Where(f => !f.Contains("CrashHandler", StringComparison.OrdinalIgnoreCase))
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(30)
                .ToList();

            foreach (var p in running)
            {
                try
                {
                    if (p.HasExited || Instances.Any(i => i.Pid == p.Id)) continue;
                    DateTime procStartUtc;
                    try { procStartUtc = p.StartTime.ToUniversalTime(); }
                    catch { continue; }

                    foreach (var fi in logFiles)
                    {
                        DateTime logStartUtc = TryParseRobloxLogStartUtc(fi.Name) ?? fi.CreationTimeUtc;
                        if (Math.Abs((logStartUtc - procStartUtc).TotalSeconds) > 45) continue;
                        if (!TryParseAdoptedLogInfo(fi.FullName, out long uid, out long placeId, out bool isInGame, out bool hasIssue, out long endOffset))
                            continue;
                        if (uid != inst.UserId) continue;

                        var acc = _configStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
                        if (acc == null) return false;
                        string? exe = Win32Interop.TryGetProcessCommandLine(p.Id);
                        string ver = exe != null ? (Path.GetFileName(Path.GetDirectoryName(exe)!) ?? "-") : "-";
                        BindAdoptedProcess(inst, acc, p.Id, procStartUtc, ver, fi.FullName, endOffset, placeId, isInGame, hasIssue);
                        return true;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }
        return false;
    }

    private void BindAdoptedProcess(
        InstanceState inst,
        AccountConfig acc,
        int pid,
        DateTime startedAtUtc,
        string version,
        string logPath,
        long logOffset,
        long placeId,
        bool isInGame,
        bool hasIssue)
    {
        nint hwnd = Win32Interop.FindMainRobloxWindow(pid);
        bool launchNormal = IsAccountAlwaysNormal(acc);
        long expectedPlace = acc.TargetPlaceId > 0 ? acc.TargetPlaceId : _configStore.Config.DefaultPlaceId;

        inst.Pid = pid;
        inst.Hwnd = hwnd;
        inst.StartedAtUtc = startedAtUtc;
        inst.JoinStartedUtc = startedAtUtc;
        inst.RobloxVersion = version;
        inst.LogFilePath = logPath;
        inst.LogReadOffset = logOffset;
        inst.IsNormalWindow = launchNormal;
        inst.DesiredRunning = acc.AutoRestart && !launchNormal;
        if (placeId > 0) inst.PlaceId = placeId;
        inst.IsInGameReported = isInGame && !hasIssue;
        inst.LastErrorCode = hasIssue ? "Adopted disconnected/error window" : string.Empty;
        inst.Status = inst.IsInGameReported
            ? ((expectedPlace > 0 && inst.PlaceId > 0 && inst.PlaceId != expectedPlace) ? InstanceRunStatus.HomeStuck : InstanceRunStatus.InGame)
            : InstanceRunStatus.HomeStuck;
        inst.StatusDetail = inst.IsInGameReported
            ? $"Adopted · Place {inst.PlaceId}"
            : "Adopted · Needs rejoin";

        if (hwnd != 0 && !launchNormal && FocusedAccountId != inst.AccountId)
            RunOnUi(() => ParkBehindApp(hwnd, inst.IsCleanIsolated || inst.ExecutorConnected));
    }

    private static DateTime? TryParseRobloxLogStartUtc(string fileName)
    {
        var m = System.Text.RegularExpressions.Regex.Match(fileName, @"_(\d{4})(\d{2})(\d{2})T(\d{2})(\d{2})(\d{2})Z_");
        if (!m.Success) return null;
        if (int.TryParse(m.Groups[1].Value, out int y) &&
            int.TryParse(m.Groups[2].Value, out int mo) &&
            int.TryParse(m.Groups[3].Value, out int d) &&
            int.TryParse(m.Groups[4].Value, out int h) &&
            int.TryParse(m.Groups[5].Value, out int mi) &&
            int.TryParse(m.Groups[6].Value, out int s))
        {
            try { return new DateTime(y, mo, d, h, mi, s, DateTimeKind.Utc); } catch { }
        }
        return null;
    }

    private static bool TryParseAdoptedLogInfo(
        string logPath,
        out long userId,
        out long placeId,
        out bool isInGame,
        out bool hasIssue,
        out long endOffset)
    {
        userId = 0;
        placeId = 0;
        isInGame = false;
        hasIssue = false;
        endOffset = 0;
        try
        {
            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, System.Text.Encoding.UTF8);
            string text = sr.ReadToEnd();
            endOffset = fs.Position;

            var uidMatch = System.Text.RegularExpressions.Regex.Match(text, @"rbxuid=(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (uidMatch.Success)
                _ = long.TryParse(uidMatch.Groups[1].Value, out userId);

            var placeMatches = System.Text.RegularExpressions.Regex.Matches(
                text,
                @"(?:Joining\s+game\s+[0-9a-f-]+\s+place\s+|placeId[=:]\s*)(\d+)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (placeMatches.Count > 0)
                _ = long.TryParse(placeMatches[^1].Groups[1].Value, out placeId);

            int joinIdx = Math.Max(
                text.LastIndexOf("Connection accepted from", StringComparison.OrdinalIgnoreCase),
                text.LastIndexOf("! Joining game", StringComparison.OrdinalIgnoreCase));
            int issueIdx = Math.Max(
                text.LastIndexOf("Disconnected from game", StringComparison.OrdinalIgnoreCase),
                Math.Max(
                    text.LastIndexOf("OnStopConnection", StringComparison.OrdinalIgnoreCase),
                    Math.Max(
                        text.LastIndexOf("LeaveGame", StringComparison.OrdinalIgnoreCase),
                        text.LastIndexOf("expired token", StringComparison.OrdinalIgnoreCase))));

            isInGame = joinIdx >= 0 && joinIdx > issueIdx && placeId > 0;
            hasIssue = issueIdx > joinIdx;
            return userId > 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task TelemetryLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                bool shouldTrim = _configStore.Config.AutoTrimMemory &&
                                  (DateTime.UtcNow - _lastTrimUtc).TotalSeconds >= Math.Max(5, _configStore.Config.MemoryTrimIntervalSeconds);

                foreach (var inst in Instances.ToList())
                {
                    if (inst.Pid <= 0) continue;

                    try
                    {
                        using var p = Process.GetProcessById(inst.Pid);
                        if (p.HasExited)
                        {
                            int exitCode = -1;
                            try { exitCode = p.ExitCode; } catch { }
                            if (exitCode == 0 && string.IsNullOrEmpty(inst.LastErrorCode) && inst.IsInGameReported && (inst.IsNormalWindow || inst.IsFocused))
                            {
                                // Clean manual window close (Alt+F4 / X on visible window): do NOT auto-rejoin!
                                inst.DesiredRunning = false;
                                SaveActiveSessionSnapshot();
                                ResetStoppedState(inst, "Closed manually");
                            }
                            else
                            {
                                ResetStoppedState(inst, exitCode == 0 ? "Process exited" : $"Crashed (Exit {exitCode})");
                            }
                            continue;
                        }

                        p.Refresh();
                        double ramMb = p.WorkingSet64 / (1024.0 * 1024.0);
                        DateTime now = DateTime.UtcNow;
                        double cpuPct = inst.CpuPercent;

                        if (inst.LastCpuSampleUtc != default)
                        {
                            double wallMs = (now - inst.LastCpuSampleUtc).TotalMilliseconds;
                            double procMs = (p.TotalProcessorTime - inst.LastTotalProcessorTime).TotalMilliseconds;
                            if (wallMs > 100)
                                cpuPct = Math.Clamp(procMs / (wallMs * Environment.ProcessorCount) * 100.0, 0, 100);
                        }

                        inst.LastTotalProcessorTime = p.TotalProcessorTime;
                        inst.LastCpuSampleUtc = now;
                        inst.RamMb = ramMb;
                        inst.CpuPercent = cpuPct;

                        double uptimeSec = 0;
                        if (inst.StartedAtUtc.HasValue)
                        {
                            var up = now - inst.StartedAtUtc.Value;
                            uptimeSec = up.TotalSeconds;
                            inst.UptimeText = up.TotalHours >= 1
                                ? $"{(int)up.TotalHours:D2}:{up.Minutes:D2}:{up.Seconds:D2}"
                                : $"00:{up.Minutes:D2}:{up.Seconds:D2}";
                        }

                        if (inst.Hwnd == 0 || !Win32Interop.IsWindow(inst.Hwnd) ||
                            Win32Interop.GetWindowClassName(inst.Hwnd) != "WINDOWSCLIENT")
                        {
                            nint hwnd = Win32Interop.FindMainRobloxWindow(inst.Pid);
                            if (hwnd != 0)
                            {
                                inst.Hwnd = hwnd;
                                RunOnUi(() =>
                                {
                                    if (inst.IsNormalWindow)
                                        RestoreNormalWindowBounds(hwnd, 0, keepIfAlreadyOnScreen: true);
                                    else if (FocusedAccountId != inst.AccountId)
                                        ParkBehindApp(hwnd, inst.IsCleanIsolated || inst.ExecutorConnected);
                                    WindowCaptured?.Invoke(inst);
                                });
                            }
                        }
                        else if (!inst.IsNormalWindow && FocusedAccountId != inst.AccountId)
                        {
                            // Self-heal if Roblox recreated, maximized, or moved ANY managed window back on-screen
                            bool toolNow = inst.IsCleanIsolated || inst.ExecutorConnected;
                            var bounds = BackgroundSourceBoundsProvider?.Invoke() ?? (-16000, -16000, 800, 450);
                            RunOnUi(() => Win32Interop.ParkStrayWindowsForProcess(
                                inst.Pid, bounds.x, bounds.y, bounds.w, bounds.h,
                                _configStore.Config.HideTaskbarButtons, setToolWindow: toolNow));
                        }

                        if (uptimeSec >= 45 && inst.Status == InstanceRunStatus.InGame && !inst.IsFocused && !inst.IsNormalWindow &&
                            (_configStore.Config.EnableEcoQoS || _configStore.Config.LowerBackgroundPriority))
                        {
                            Win32Interop.ApplyBackgroundResourcePolicy(
                                inst.Pid,
                                _configStore.Config.EnableEcoQoS,
                                _configStore.Config.LowerBackgroundPriority);
                        }
                        else if (uptimeSec >= 45 && inst.IsInGameReported)
                        {
                            try
                            {
                                if (p.PriorityClass == ProcessPriorityClass.AboveNormal)
                                    p.PriorityClass = ProcessPriorityClass.Normal;
                            }
                            catch { }
                        }

                        if (shouldTrim && !inst.IsFocused && !inst.IsNormalWindow && inst.Status == InstanceRunStatus.InGame && uptimeSec >= 45)
                        {
                            Win32Interop.TrimProcessMemory(inst.Pid);
                        }
                    }
                    catch
                    {
                        ResetStoppedState(inst, "Process terminated");
                    }
                }

                if (shouldTrim) _lastTrimUtc = DateTime.UtcNow;
                SyncAllProcessAudio();
                RunOnUi(() => TelemetryUpdated?.Invoke());
            }
            catch { }

            await Task.Delay(1500, _cts.Token);
        }
    }

    private static void ResetStoppedState(InstanceState inst, string reason)
    {
        if (inst.IsNormalWindow)
            inst.DesiredRunning = false;
        inst.Pid = 0;
        inst.Hwnd = 0;
        inst.IsNormalWindow = false;
        inst.RamMb = 0;
        inst.CpuPercent = 0;
        inst.UptimeText = "--:--:--";
        inst.ExecutorConnected = false;
        inst.IsInGameReported = false;
        inst.LastHeartbeatUtc = null;
        inst.HomeWarningSinceUtc = null;
        if (inst.Status != InstanceRunStatus.Restarting && inst.Status != InstanceRunStatus.WaitingForInternet)
        {
            inst.Status = InstanceRunStatus.Stopped;
            inst.StatusDetail = reason;
        }
    }

    private static void RunOnUi(Action action)
    {
        var disp = Application.Current?.Dispatcher;
        if (disp == null)
        {
            action();
            return;
        }
        if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;
        if (disp.CheckAccess()) action();
        else disp.BeginInvoke(action);
    }

    public void Dispose()
    {
        _cts.Cancel();
    }
}
