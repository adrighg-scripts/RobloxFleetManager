using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using RobloxFleetManager.Models;

namespace RobloxFleetManager.Services;

public sealed class WatchdogService : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly InstanceManager _manager;
    private readonly HttpClient _netCheckHttp = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly CancellationTokenSource _cts = new();

    private static readonly string RobloxLogsDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "logs");

    public bool IsInternetOnline { get; private set; } = true;
    private bool _wasOffline;

    public event Action<bool>? InternetStatusChanged;

    public WatchdogService(ConfigStore configStore, InstanceManager manager)
    {
        _configStore = configStore;
        _manager = manager;
        Task.Run(WatchLoopAsync);
    }

    private async Task<bool> CheckInternetAsync()
    {
        if (!_configStore.Config.DetectInternetOutage) return true;
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable())
                return false;
        }
        catch { }

        string[] endpoints =
        {
            "https://clients3.google.com/generate_204",
            "https://1.1.1.1/cdn-cgi/trace",
            "https://users.roblox.com/"
        };
        foreach (string url in endpoints)
        {
            try
            {
                using var res = await _netCheckHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, _cts.Token);
                if ((int)res.StatusCode is >= 200 and < 500)
                    return true;
            }
            catch { }
        }
        return false;
    }

    private async Task WatchLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                bool online = await CheckInternetAsync();
                if (online != IsInternetOnline)
                {
                    IsInternetOnline = online;
                    InternetStatusChanged?.Invoke(online);
                    _manager.AddWatchdogLog(online
                        ? "Internet connection RESTORED. Initiating smart fleet recovery..."
                        : "Internet connection LOST. Preserving desired states & pausing restarts.");
                }

                if (!online)
                {
                    _wasOffline = true;
                    foreach (var inst in _manager.Instances.ToList())
                    {
                        if (inst.DesiredRunning && inst.Status != InstanceRunStatus.WaitingForInternet)
                        {
                            inst.Status = InstanceRunStatus.WaitingForInternet;
                            inst.StatusDetail = "Waiting for Internet...";
                            inst.OutageDetectedUtc ??= DateTime.UtcNow;
                            inst.SoftReconnectAttempted = false;
                        }
                    }
                    await Task.Delay(3000, _cts.Token);
                    continue;
                }

                // Internet just came back online after outage
                if (_wasOffline)
                {
                    _wasOffline = false;
                    await HandleInternetRestoredAsync();
                }

                if (_configStore.Config.WatchdogEnabled)
                {
                    await InspectInstancesAsync();
                }
            }
            catch { }

            await Task.Delay(3000, _cts.Token);
        }
    }

    private async Task HandleInternetRestoredAsync()
    {
        int softGrace = Math.Max(5, _configStore.Config.SoftReconnectGraceSeconds);
        foreach (var inst in _manager.Instances.ToList())
        {
            if (!inst.DesiredRunning || inst.IsNormalWindow) continue;

            if (inst.Pid <= 0)
            {
                _ = _manager.LaunchAccountAsync(inst.AccountId, markDesired: true);
                continue;
            }

            if (!inst.IsCleanIsolated && inst.ExecutorConnected)
            {
                var acc = _configStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
                long targetPlace = (acc?.TargetPlaceId > 0 ? acc.TargetPlaceId : _configStore.Config.DefaultPlaceId);
                inst.Status = InstanceRunStatus.Joining;
                inst.StatusDetail = $"Internet back: attempting soft rejoin ({softGrace}s)...";
                inst.OutageDetectedUtc = DateTime.UtcNow;
                _manager.QueueSoftRejoin(inst.AccountId, targetPlace, acc?.TargetJobId ?? "");
            }
            else
            {
                // Clean or disconnected living instance: give brief reconnect moment, else hard restart
                inst.OutageDetectedUtc = DateTime.UtcNow;
                inst.StatusDetail = "Internet back: checking client recovery...";
            }
        }
        await Task.CompletedTask;
    }

    private async Task InspectInstancesAsync()
    {
        DateTime now = DateTime.UtcNow;

        foreach (var inst in _manager.Instances.ToList())
        {
            if (!inst.DesiredRunning || inst.IsNormalWindow) continue;
            if (inst.Status is InstanceRunStatus.Starting or InstanceRunStatus.Queued or InstanceRunStatus.Restarting)
                continue;

            // 1. Dead process auto-restart
            if (inst.Pid <= 0)
            {
                await _manager.RestartInstanceAsync(inst.AccountId, "Unexpected exit / Crash");
                continue;
            }

            // 2. Post-outage soft-reconnect timeout check
            if (inst.OutageDetectedUtc.HasValue)
            {
                double outageSec = (now - inst.OutageDetectedUtc.Value).TotalSeconds;
                if (inst.IsInGameReported && inst.PlaceId > 0 && string.IsNullOrEmpty(inst.LastErrorCode))
                {
                    inst.OutageDetectedUtc = null;
                    inst.Status = InstanceRunStatus.InGame;
                }
                else if (outageSec >= Math.Max(10, _configStore.Config.SoftReconnectGraceSeconds))
                {
                    inst.OutageDetectedUtc = null;
                    await _manager.RestartInstanceAsync(inst.AccountId, "Post-outage rejoin failed / timed out");
                    continue;
                }
            }

            // 3. Executor-enabled instances: use reliable Bridge Heartbeat telemetry
            if (!inst.IsCleanIsolated)
            {
                if (inst.ExecutorConnected && inst.LastHeartbeatUtc.HasValue)
                {
                    double staleSec = (now - inst.LastHeartbeatUtc.Value).TotalSeconds;
                    if (staleSec > _configStore.Config.HeartbeatTimeoutSeconds)
                    {
                        await _manager.RestartInstanceAsync(inst.AccountId, $"Heartbeat froze ({staleSec:F0}s)");
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(inst.LastErrorCode))
                    {
                        inst.Status = InstanceRunStatus.Disconnected;
                        inst.StatusDetail = inst.LastErrorCode;
                        await _manager.RestartInstanceAsync(inst.AccountId, $"Disconnected ({inst.LastErrorCode})");
                        continue;
                    }

                    // Anti-Home-Menu-Stuck guard: only restart on Home Menu if never reached In-Game yet OR has error;
                    // if player already played & manually left without error, do NOT auto-rejoin!
                    if (inst.PlaceId <= 0 || !inst.IsInGameReported)
                    {
                        if (!string.IsNullOrEmpty(inst.LastErrorCode))
                        {
                            await _manager.RestartInstanceAsync(inst.AccountId, $"Error / Kick ({inst.LastErrorCode})");
                            continue;
                        }
                        if (inst.Status == InstanceRunStatus.InGame)
                        {
                            // Transitioned from InGame -> Home Menu with no error = user clicked Leave Game manually
                            _manager.KillInstance(inst.AccountId, clearDesired: true, reason: "Left game manually");
                            continue;
                        }
                        inst.HomeWarningSinceUtc ??= now;
                        double stuckSec = (now - inst.HomeWarningSinceUtc.Value).TotalSeconds;
                        inst.Status = InstanceRunStatus.HomeStuck;
                        inst.StatusDetail = $"Home/Menu detected ({stuckSec:F0}s)";
                        if (stuckSec >= _configStore.Config.HomeStuckGraceSeconds)
                        {
                            await _manager.RestartInstanceAsync(inst.AccountId, "Stuck in Roblox Home Menu during join");
                            continue;
                        }
                    }
                    else
                    {
                        inst.HomeWarningSinceUtc = null;
                        inst.Status = InstanceRunStatus.InGame;
                    }
                }
                else if (inst.JoinStartedUtc.HasValue)
                {
                    // Even before bridge connects, check passive log for kick/disconnect + join timeout
                    string? logEvent = InspectPassiveRobloxLog(inst);
                    if (logEvent != null)
                    {
                        await _manager.RestartInstanceAsync(inst.AccountId, logEvent);
                        continue;
                    }

                    double joinSec = (now - inst.JoinStartedUtc.Value).TotalSeconds;
                    if (joinSec > _configStore.Config.JoinTimeoutSeconds + 45)
                    {
                        await _manager.RestartInstanceAsync(inst.AccountId, "Join / Bridge startup timeout");
                        continue;
                    }
                }
            }
            else
            {
                // 4. Strict CLEAN / NO-EXECUTOR monitoring: 100% passive OS & local Roblox log parsing
                string? passiveIssue = InspectPassiveRobloxLog(inst);
                if (passiveIssue != null)
                {
                    await _manager.RestartInstanceAsync(inst.AccountId, $"[Clean Watchdog] {passiveIssue}");
                    continue;
                }

                if (inst.Status == InstanceRunStatus.Joining && inst.JoinStartedUtc.HasValue)
                {
                    double joinSec = (now - inst.JoinStartedUtc.Value).TotalSeconds;
                    // Only treat as stuck if the game window never even appeared (when log wasn't matched)
                    if (joinSec > _configStore.Config.JoinTimeoutSeconds + 30 &&
                        (inst.Hwnd == 0 || !string.IsNullOrEmpty(inst.LogFilePath)))
                    {
                        await _manager.RestartInstanceAsync(inst.AccountId, "[Clean Watchdog] Join / Home timeout");
                        continue;
                    }
                }
            }
        }
    }

    private string? InspectPassiveRobloxLog(InstanceState inst)
    {
        if (!Directory.Exists(RobloxLogsDir)) return null;

        if (string.IsNullOrEmpty(inst.LogFilePath) || !File.Exists(inst.LogFilePath))
        {
            try
            {
                string uidToken = inst.UserId > 0 ? $"rbxuid={inst.UserId}" : string.Empty;
                DateTime minTime = (inst.StartedAtUtc ?? DateTime.UtcNow).AddSeconds(-10);
                var candidates = Directory.GetFiles(RobloxLogsDir, "*Player*.log")
                    .Where(f => !f.Contains("CrashHandler", StringComparison.OrdinalIgnoreCase))
                    .Select(f => new FileInfo(f))
                    .Where(f => f.LastWriteTimeUtc >= minTime)
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Take(12);

                foreach (var fi in candidates)
                {
                    try
                    {
                        using var lfs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var lsr = new StreamReader(lfs, Encoding.UTF8);
                        char[] buf = new char[8192];
                        int read = lsr.Read(buf, 0, buf.Length);
                        string head = new string(buf, 0, read);
                        if (!string.IsNullOrEmpty(uidToken) && head.Contains(uidToken, StringComparison.OrdinalIgnoreCase))
                        {
                            inst.LogFilePath = fi.FullName;
                            inst.LogReadOffset = 0;
                            break;
                        }
                    }
                    catch { }
                }
            }
            catch { return null; }
        }

        if (string.IsNullOrEmpty(inst.LogFilePath) || !File.Exists(inst.LogFilePath))
            return null;

        try
        {
            using var fs = new FileStream(inst.LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length <= inst.LogReadOffset) return null;
            fs.Seek(inst.LogReadOffset, SeekOrigin.Begin);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            string chunk = sr.ReadToEnd();
            inst.LogReadOffset = fs.Position;

            if (chunk.Contains("Connection accepted from", StringComparison.OrdinalIgnoreCase) ||
                chunk.Contains("! Joining game", StringComparison.OrdinalIgnoreCase) ||
                chunk.Contains("Sending join request", StringComparison.OrdinalIgnoreCase))
            {
                inst.Status = InstanceRunStatus.InGame;
                inst.IsInGameReported = true;
                inst.StatusDetail = $"In-Game (Clean · Place {inst.PlaceId})";
            }

            if (chunk.Contains("Disconnected from game", StringComparison.OrdinalIgnoreCase) ||
                chunk.Contains("Connection lost", StringComparison.OrdinalIgnoreCase) ||
                chunk.Contains("OnStopConnection", StringComparison.OrdinalIgnoreCase) ||
                chunk.Contains("Error code: 277", StringComparison.OrdinalIgnoreCase) ||
                chunk.Contains("Error code: 279", StringComparison.OrdinalIgnoreCase) ||
                chunk.Contains("Error code: 267", StringComparison.OrdinalIgnoreCase) ||
                chunk.Contains("Error code: 268", StringComparison.OrdinalIgnoreCase))
            {
                inst.Status = InstanceRunStatus.Disconnected;
                return "Disconnected from server";
            }

            // Explicit manual leave (no Error code / Lost connection): stop cleanly and do NOT auto-rejoin!
            if (chunk.Contains("LeaveGame", StringComparison.OrdinalIgnoreCase) ||
                chunk.Contains("OnLeaveGame", StringComparison.OrdinalIgnoreCase) ||
                chunk.Contains("Returning to Roblox App", StringComparison.OrdinalIgnoreCase))
            {
                _manager.KillInstance(inst.AccountId, clearDesired: true, reason: "Left game manually");
                return null;
            }
        }
        catch { }

        return null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _netCheckHttp.Dispose();
    }
}
