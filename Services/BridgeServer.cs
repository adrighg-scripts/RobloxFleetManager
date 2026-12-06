using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using RobloxFleetManager.Models;
using RobloxFleetManager.Native;

namespace RobloxFleetManager.Services;

public sealed class BridgeServer : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly InstanceManager _manager;
    private readonly WeaoRddService _weao;
    private readonly WatchdogService _watchdog;
    private readonly ThemeManager _themes;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public bool IsListening { get; private set; }
    public string LastError { get; private set; } = string.Empty;

    public BridgeServer(
        ConfigStore configStore,
        InstanceManager manager,
        WeaoRddService weao,
        WatchdogService watchdog,
        ThemeManager themes)
    {
        _configStore = configStore;
        _manager = manager;
        _weao = weao;
        _watchdog = watchdog;
        _themes = themes;
    }

    public void Start()
    {
        try
        {
            _listener.Prefixes.Clear();
            _listener.Prefixes.Add($"http://127.0.0.1:{_configStore.Config.ApiPort}/");
            _listener.Start();
            IsListening = true;
            LastError = string.Empty;
            Task.Run(AcceptLoopAsync);
        }
        catch (Exception ex)
        {
            IsListening = false;
            LastError = ex.Message;
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested && _listener.IsListening)
        {
            try
            {
                var ctx = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleRequestAsync(ctx));
            }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        string path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
        if (string.IsNullOrEmpty(path)) path = "/";

        try
        {
            string bodyStr = string.Empty;
            if (req.HasEntityBody)
            {
                using var sr = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
                bodyStr = await sr.ReadToEndAsync();
            }

            JsonElement bodyJson = default;
            bool hasJson = false;
            if (!string.IsNullOrWhiteSpace(bodyStr))
            {
                try
                {
                    using var doc = JsonDocument.Parse(bodyStr);
                    bodyJson = doc.RootElement.Clone();
                    hasJson = true;
                }
                catch { }
            }

            // 1) Bridge Isolation Gate & Heartbeat
            if (path == "/bridge/check" && req.HttpMethod == "POST")
            {
                var inst = ResolveBridgeInstance(hasJson ? bodyJson : default);
                if (inst == null)
                {
                    if (IsConfigAccountClean(hasJson ? bodyJson : default))
                    {
                        await WriteJsonAsync(res, 403, new { allowed = false, isolated = true, reason = "CLEAN_NEVER_TOUCH" });
                        return;
                    }
                    await WriteJsonAsync(res, 200, new { allowed = true, isolated = false, untracked = true });
                    return;
                }
                if (inst.IsCleanIsolated)
                {
                    await WriteJsonAsync(res, 403, new { allowed = false, isolated = true, reason = "CLEAN_NEVER_TOUCH" });
                    return;
                }
                if (inst.Pid == 0)
                    _manager.TryBindExternalProcessForInstance(inst);
                await WriteJsonAsync(res, 200, new { allowed = true, isolated = false });
                return;
            }

            if (path == "/bridge/heartbeat" && req.HttpMethod == "POST")
            {
                var inst = ResolveBridgeInstance(hasJson ? bodyJson : default);
                if (inst == null)
                {
                    await WriteJsonAsync(res, 200, new { ok = true, isolated = false });
                    return;
                }
                if (inst.IsCleanIsolated)
                {
                    await WriteJsonAsync(res, 403, new { ok = false, isolated = true });
                    return;
                }

                if (inst.Pid == 0)
                    _manager.TryBindExternalProcessForInstance(inst);
                inst.ExecutorConnected = true;
                inst.LastHeartbeatUtc = DateTime.UtcNow;

                long placeId = hasJson && bodyJson.TryGetProperty("placeId", out var pidEl) && pidEl.TryGetInt64(out long pVal) ? pVal : 0;
                string jobId = hasJson && bodyJson.TryGetProperty("jobId", out var jidEl) ? (jidEl.GetString() ?? "") : "";
                bool inGame = hasJson && bodyJson.TryGetProperty("inGame", out var igEl) && igEl.ValueKind == JsonValueKind.True;
                string errCode = hasJson && bodyJson.TryGetProperty("errorCode", out var errEl) ? (errEl.GetString() ?? "") : "";

                if (placeId > 0) inst.PlaceId = placeId;
                if (!string.IsNullOrEmpty(jobId)) inst.JobId = jobId;
                inst.IsInGameReported = inGame && placeId > 0;
                inst.LastErrorCode = errCode;

                if (inst.IsInGameReported && string.IsNullOrEmpty(errCode))
                {
                    inst.Status = InstanceRunStatus.InGame;
                    inst.StatusDetail = $"In-Game · Place {placeId}";
                }

                var cfg = _configStore.Config;
                bool isNormal = inst.IsNormalWindow;
                bool unthrottled = inst.IsFocused || isNormal;
                var perf = new
                {
                    normalMode = isNormal,
                    focused = unthrottled,
                    targetFps = unthrottled ? cfg.FocusFpsCap : cfg.BackgroundFpsCap,
                    disable3d = !unthrottled && cfg.Disable3dRenderingInBackground,
                    muteAudio = !unthrottled && cfg.MuteBackgroundAudio
                };

                var scripts = _manager.DrainScriptsForUser(inst.UserId);
                var rejoin = _manager.TakePendingRejoin(inst.UserId);

                await WriteJsonAsync(res, 200, new
                {
                    ok = true,
                    isolated = false,
                    perf,
                    scripts,
                    rejoinPlaceId = rejoin?.placeId ?? 0,
                    rejoinJobId = rejoin?.jobId ?? ""
                });
                return;
            }

            if (path == "/bridge/console" && req.HttpMethod == "POST" && hasJson)
            {
                var inst = ResolveBridgeInstance(bodyJson);
                if (inst != null && inst.IsCleanIsolated)
                {
                    await WriteJsonAsync(res, 403, new { error = "CLEAN_ISOLATED" });
                    return;
                }
                long uid = bodyJson.TryGetProperty("userId", out var u) && u.TryGetInt64(out long uv) ? uv : 0;
                string uname = bodyJson.TryGetProperty("username", out var un) ? (un.GetString() ?? "") : "";
                string level = bodyJson.TryGetProperty("level", out var lv) ? (lv.GetString() ?? "Output") : "Output";
                string text = bodyJson.TryGetProperty("text", out var tx) ? (tx.GetString() ?? "") : "";
                _manager.AddConsoleLog(uid, uname, level, text);
                await WriteJsonAsync(res, 200, new { ok = true });
                return;
            }

            // 2) Full REST API for Antigravity MCP & Automation
            if (path == "/api/status" && req.HttpMethod == "GET")
            {
                await WriteJsonAsync(res, 200, new
                {
                    internetOnline = _watchdog.IsInternetOnline,
                    runningCount = _manager.RunningCount,
                    totalRamMb = Math.Round(_manager.TotalRamMb, 1),
                    totalCpuPercent = Math.Round(_manager.TotalCpuPercent, 1),
                    focusedAccountId = _manager.FocusedAccountId,
                    theme = _themes.CurrentTheme.Name,
                    globalRobloxVersion = _configStore.Config.GlobalRobloxVersion,
                    weao = new
                    {
                        currentWindows = _weao.CurrentVersion,
                        pastWindows = _weao.PastVersion,
                        executor = _weao.ExecutorStatus
                    }
                });
                return;
            }

            if (path == "/api/instances" && req.HttpMethod == "GET")
            {
                var list = _manager.Instances.Select(i => new
                {
                    accountId = i.AccountId,
                    accountName = i.AccountName,
                    userId = i.UserId,
                    pid = i.Pid,
                    uptime = i.UptimeText,
                    status = i.Status.ToString(),
                    statusDetail = i.StatusDetail,
                    ramMb = Math.Round(i.RamMb, 1),
                    cpuPercent = Math.Round(i.CpuPercent, 2),
                    robloxVersion = i.RobloxVersion,
                    placeId = i.PlaceId,
                    jobId = i.JobId,
                    focused = i.IsFocused,
                    normalWindow = i.IsNormalWindow,
                    alwaysNormalMode = i.EffectiveAlwaysNormal,
                    autoRestart = i.AutoRestart,
                    desiredRunning = i.DesiredRunning,
                    executorMode = i.ExecutorMode.ToString(),
                    executorAllowed = !i.IsCleanIsolated,
                    executorConnected = i.ExecutorConnected,
                    restartCount = i.RestartCount
                });
                await WriteJsonAsync(res, 200, new { count = _manager.Instances.Count, instances = list });
                return;
            }

            if (path == "/api/weao" && req.HttpMethod == "GET")
            {
                if (req.QueryString["refresh"] == "1")
                    await _weao.RefreshAsync(_configStore.Config.SelectedExploitSlug);
                await WriteJsonAsync(res, 200, new
                {
                    current = _weao.CurrentVersion,
                    past = _weao.PastVersion,
                    executor = _weao.ExecutorStatus,
                    knownVersions = _weao.KnownVersions
                });
                return;
            }

            if (path == "/api/weao/download" && req.HttpMethod == "POST" && hasJson)
            {
                string hash = bodyJson.TryGetProperty("versionHash", out var vh) ? (vh.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(hash))
                {
                    await WriteJsonAsync(res, 400, new { error = "Missing versionHash" });
                    return;
                }
                string folder = await _weao.DownloadVersionAsync(hash);
                await WriteJsonAsync(res, 200, new { ok = true, versionHash = hash, installedPath = folder });
                return;
            }

            if (path == "/api/launch" && req.HttpMethod == "POST" && hasJson)
            {
                string target = bodyJson.TryGetProperty("target", out var t) ? (t.GetString() ?? "") : "";
                long placeId = bodyJson.TryGetProperty("placeId", out var pl) && pl.TryGetInt64(out long pv) ? pv : 0;
                string? jobId = bodyJson.TryGetProperty("jobId", out var j) ? j.GetString() : null;
                long followUserId = bodyJson.TryGetProperty("followUserId", out var fu) && fu.TryGetInt64(out long fuv) ? fuv : 0;

                var targets = ResolveTargetAccounts(target);
                if (targets.Count == 0) { await WriteJsonAsync(res, 404, new { error = "Account or group not found" }); return; }

                if (targets.Count == 1 && !target.StartsWith("group:", StringComparison.OrdinalIgnoreCase) && !target.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    var single = targets[0];
                    bool ok = await _manager.LaunchAccountAsync(single.AccountId, placeId, jobId, followUserId);
                    await WriteJsonAsync(res, ok ? 200 : 500, new { ok, accountId = single.AccountId, pid = single.Pid, status = single.StatusDetail });
                    return;
                }

                _ = Task.Run(async () =>
                {
                    int stagger = Math.Clamp(_configStore.Config.StaggerLaunchSeconds, 1, 60);
                    for (int idx = 0; idx < targets.Count; idx++)
                    {
                        if (_cts.IsCancellationRequested) break;
                        try { await _manager.LaunchAccountAsync(targets[idx].AccountId, placeId, jobId, followUserId); } catch { }
                        if (idx + 1 < targets.Count)
                            try { await Task.Delay(TimeSpan.FromSeconds(stagger), _cts.Token); } catch { break; }
                    }
                });
                await WriteJsonAsync(res, 200, new { ok = true, queuedCount = targets.Count, accounts = targets.Select(a => a.AccountName) });
                return;
            }

            if (path == "/api/stop" && req.HttpMethod == "POST" && hasJson)
            {
                string target = bodyJson.TryGetProperty("target", out var t) ? (t.GetString() ?? "") : "";
                var targets = ResolveTargetAccounts(target);
                if (targets.Count == 0) { await WriteJsonAsync(res, 404, new { error = "Account or group not found" }); return; }
                foreach (var item in targets)
                    _manager.KillInstance(item.AccountId, clearDesired: true, reason: "Stopped via Remote API");
                await WriteJsonAsync(res, 200, new { ok = true, stoppedCount = targets.Count });
                return;
            }

            if (path == "/api/restart" && req.HttpMethod == "POST" && hasJson)
            {
                string target = bodyJson.TryGetProperty("target", out var t) ? (t.GetString() ?? "") : "";
                var targets = ResolveTargetAccounts(target);
                if (targets.Count == 0) { await WriteJsonAsync(res, 404, new { error = "Account or group not found" }); return; }
                if (targets.Count == 1)
                {
                    await _manager.RestartInstanceAsync(targets[0].AccountId, "Restarted via Remote API");
                    await WriteJsonAsync(res, 200, new { ok = true, accountId = targets[0].AccountId, pid = targets[0].Pid });
                    return;
                }
                _ = Task.Run(async () =>
                {
                    foreach (var item in targets)
                    {
                        if (_cts.IsCancellationRequested) break;
                        try { await _manager.RestartInstanceAsync(item.AccountId, "Restarted via Remote API"); } catch { }
                    }
                });
                await WriteJsonAsync(res, 200, new { ok = true, restartedCount = targets.Count });
                return;
            }

            if (path == "/api/accounts" && req.HttpMethod == "GET")
            {
                var cfg = _configStore.Config;
                var exec = ExecutorDiscoveryService.GetActiveProfile(cfg);
                var accounts = cfg.Accounts.Select(a =>
                {
                    var inst = _manager.FindByAccountId(a.Id);
                    return new
                    {
                        accountId = a.Id,
                        username = a.Username,
                        displayName = a.DisplayName,
                        alias = a.Alias,
                        userId = a.UserId,
                        groupName = string.IsNullOrWhiteSpace(a.GroupName) ? "Default" : a.GroupName,
                        enabled = a.Enabled,
                        autoStartOnLaunch = a.AutoStartOnLaunch,
                        alwaysNormalMode = a.AlwaysNormalMode,
                        autoRestart = a.AutoRestart,
                        targetPlaceId = a.TargetPlaceId,
                        privateServerUrl = a.PrivateServerUrl,
                        executorMode = a.ExecutorMode.ToString(),
                        isClean = a.IsCleanIsolated,
                        hasCookie = a.HasCookie,
                        pid = inst?.Pid ?? 0,
                        status = inst?.Status.ToString() ?? "Stopped",
                        statusDetail = inst?.StatusDetail ?? "Offline",
                        placeId = inst?.PlaceId ?? 0,
                        jobId = inst?.JobId ?? string.Empty,
                        ramMb = Math.Round(inst?.RamMb ?? 0, 1),
                        cpuPercent = Math.Round(inst?.CpuPercent ?? 0, 2),
                        executorConnected = inst?.ExecutorConnected ?? false,
                        focused = inst?.IsFocused ?? false,
                        normalWindow = inst?.IsNormalWindow ?? false,
                        uptime = inst?.UptimeText ?? "--"
                    };
                });
                var groups = cfg.Accounts
                    .Select(a => string.IsNullOrWhiteSpace(a.GroupName) ? "Default" : a.GroupName.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                await WriteJsonAsync(res, 200, new
                {
                    defaultPlaceId = cfg.DefaultPlaceId,
                    savedPlaces = cfg.SavedPlaces,
                    groups,
                    activeExecutor = exec == null ? null : new { exec.Id, exec.Name, exec.ScriptsPath, exec.AutoexecPath },
                    accounts
                });
                return;
            }

            if (path == "/api/scripts" && req.HttpMethod == "GET")
            {
                var cfg = _configStore.Config;
                var exec = ExecutorDiscoveryService.GetActiveProfile(cfg);
                string scriptsDir = exec?.ScriptsPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Potassium", "scripts");
                string autoexecDir = exec?.AutoexecPath ?? cfg.PotassiumAutoexecPath;

                static object ListDir(string dir, string kind)
                {
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return Array.Empty<object>();
                    return Directory.GetFiles(dir)
                        .Where(f => {
                            string ext = Path.GetExtension(f).ToLowerInvariant();
                            return ext is ".lua" or ".luau" or ".txt";
                        })
                        .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                        .Select(f =>
                        {
                            var fi = new FileInfo(f);
                            return (object)new { folder = kind, name = fi.Name, bytes = fi.Length, modifiedUtc = fi.LastWriteTimeUtc };
                        })
                        .ToArray();
                }

                await WriteJsonAsync(res, 200, new
                {
                    scriptsPath = scriptsDir,
                    autoexecPath = autoexecDir,
                    scripts = ListDir(scriptsDir, "scripts"),
                    autoexec = ListDir(autoexecDir, "autoexec")
                });
                return;
            }

            if (path == "/api/scripts/read" && req.HttpMethod == "GET")
            {
                string folder = (req.QueryString["folder"] ?? "scripts").Trim().ToLowerInvariant();
                string name = Path.GetFileName(req.QueryString["name"] ?? "");
                string? targetFile = ResolveScriptFilePath(folder, name);
                if (targetFile == null || !File.Exists(targetFile))
                {
                    await WriteJsonAsync(res, 404, new { error = "Script not found" });
                    return;
                }
                string content = await File.ReadAllTextAsync(targetFile);
                await WriteJsonAsync(res, 200, new { ok = true, folder, name, content });
                return;
            }

            if (path == "/api/scripts/save" && req.HttpMethod == "POST" && hasJson)
            {
                string folder = (bodyJson.TryGetProperty("folder", out var fEl) ? fEl.GetString() : "scripts") ?? "scripts";
                string name = Path.GetFileName((bodyJson.TryGetProperty("name", out var nEl) ? nEl.GetString() : "") ?? "");
                string content = (bodyJson.TryGetProperty("content", out var cEl) ? cEl.GetString() : "") ?? "";
                if (string.IsNullOrWhiteSpace(name))
                {
                    await WriteJsonAsync(res, 400, new { error = "Missing file name" });
                    return;
                }
                if (!name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".luau", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    name += ".lua";

                string? targetFile = ResolveScriptFilePath(folder.Trim().ToLowerInvariant(), name);
                if (targetFile == null)
                {
                    await WriteJsonAsync(res, 400, new { error = "Invalid target folder" });
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                await File.WriteAllTextAsync(targetFile, content);
                await WriteJsonAsync(res, 200, new { ok = true, folder, name });
                return;
            }

            if (path == "/api/viewport" && req.HttpMethod == "GET")
            {
                string target = req.QueryString["target"] ?? "";
                var inst = FindInstanceByTarget(target);
                if (inst == null || inst.Pid <= 0)
                {
                    await WriteJsonAsync(res, 404, new { error = "Running instance not found" });
                    return;
                }
                if (inst.Hwnd == 0 || !Win32Interop.IsWindow(inst.Hwnd))
                    inst.Hwnd = Win32Interop.FindMainRobloxWindow(inst.Pid);
                if (inst.Hwnd == 0)
                {
                    await WriteJsonAsync(res, 404, new { error = "Roblox window handle unavailable" });
                    return;
                }

                if (req.QueryString["fg"] == "1" && !inst.IsFocused)
                    _manager.FocusInstance(inst.AccountId);
                else if (req.QueryString["focus"] == "1" && !inst.IsFocused)
                    inst.IsFocused = true;

                int rawW = int.TryParse(req.QueryString["w"], out int wParsed) ? wParsed : 1280;
                int width = rawW == 0 ? 0 : Math.Clamp(rawW, 320, 1920);
                int quality = int.TryParse(req.QueryString["q"], out int qParsed) ? Math.Clamp(qParsed, 35, 95) : 85;
                byte[]? jpeg = RemoteControlInterop.CaptureWindowJpeg(inst.Hwnd, width, quality);
                if (jpeg == null || jpeg.Length == 0)
                {
                    await WriteJsonAsync(res, 503, new { error = "Capture temporarily unavailable" });
                    return;
                }
                res.StatusCode = 200;
                res.ContentType = "image/jpeg";
                res.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                res.ContentLength64 = jpeg.Length;
                await res.OutputStream.WriteAsync(jpeg);
                res.OutputStream.Close();
                return;
            }

            if (path == "/api/input" && req.HttpMethod == "POST" && hasJson)
            {
                string target = bodyJson.TryGetProperty("target", out var tEl) ? (tEl.GetString() ?? "") : "";
                var inst = FindInstanceByTarget(target);
                if (inst == null || inst.Pid <= 0)
                {
                    await WriteJsonAsync(res, 404, new { error = "Running instance not found" });
                    return;
                }
                if (inst.Hwnd == 0 || !Win32Interop.IsWindow(inst.Hwnd))
                    inst.Hwnd = Win32Interop.FindMainRobloxWindow(inst.Pid);
                if (inst.Hwnd == 0)
                {
                    await WriteJsonAsync(res, 404, new { error = "Roblox window handle unavailable" });
                    return;
                }

                bool fgMode = bodyJson.TryGetProperty("fg", out var fgEl) && fgEl.ValueKind == JsonValueKind.True;
                bool bgOnly = !fgMode;
                if (fgMode && !inst.IsFocused)
                    _manager.FocusInstance(inst.AccountId);
                else if (!inst.IsFocused)
                    inst.IsFocused = true;

                string kind = (bodyJson.TryGetProperty("kind", out var kEl) ? kEl.GetString() : "click") ?? "click";
                string kindLower = kind.Trim().ToLowerInvariant();
                nint hwnd = inst.Hwnd;

                switch (kindLower)
                {
                    case "click":
                    case "dblclick":
                    case "mousedown":
                    case "mouseup":
                    case "mousemove":
                    case "wheel":
                    case "mousedrag_rel":
                    {
                        double x = bodyJson.TryGetProperty("x", out var xEl) && xEl.TryGetDouble(out double xv) ? xv : 0.5;
                        double y = bodyJson.TryGetProperty("y", out var yEl) && yEl.TryGetDouble(out double yv) ? yv : 0.5;
                        string button = (bodyJson.TryGetProperty("button", out var bEl) ? bEl.GetString() : "left") ?? "left";
                        int dx = bodyJson.TryGetProperty("dx", out var dxEl) && dxEl.TryGetInt32(out int dxv) ? dxv : 0;
                        int dy = bodyJson.TryGetProperty("dy", out var dyEl) && dyEl.TryGetInt32(out int dyv) ? dyv : 0;
                        int delta = bodyJson.TryGetProperty("delta", out var dEl) && dEl.TryGetInt32(out int dv) ? dv : 0;
                        RemoteControlInterop.SendMouseAction(hwnd, kindLower, x, y, button, dx, dy, delta, backgroundOnly: bgOnly);
                        break;
                    }
                    case "keydown":
                    case "keyup":
                    case "keypress":
                    {
                        string key = (bodyJson.TryGetProperty("key", out var keyEl) ? keyEl.GetString() : "") ?? "";
                        RemoteControlInterop.SendKeyAction(hwnd, key, kindLower, backgroundOnly: bgOnly);
                        break;
                    }
                    case "type":
                    {
                        string text = (bodyJson.TryGetProperty("text", out var txtEl) ? txtEl.GetString() : "") ?? "";
                        bool chat = bodyJson.TryGetProperty("openChat", out var chEl) && chEl.ValueKind == JsonValueKind.True;
                        bool enter = !bodyJson.TryGetProperty("pressEnter", out var enEl) || enEl.ValueKind != JsonValueKind.False;
                        RemoteControlInterop.SendText(hwnd, text, chat, enter, backgroundOnly: bgOnly);
                        break;
                    }
                    case "reset_keys":
                        RemoteControlInterop.ReleaseMovementAndModifiers(hwnd);
                        break;
                    case "park":
                        RemoteControlInterop.ReleaseMovementAndModifiers(hwnd);
                        _manager.FocusInstance(null);
                        break;
                }

                await WriteJsonAsync(res, 200, new { ok = true });
                return;
            }

            if (path == "/api/focus" && req.HttpMethod == "POST" && hasJson)
            {
                string target = bodyJson.TryGetProperty("target", out var t) ? (t.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(target) || target == "none")
                {
                    _manager.FocusInstance(null);
                    await WriteJsonAsync(res, 200, new { ok = true, focusedAccountId = (string?)null });
                    return;
                }
                var inst = FindInstanceByTarget(target);
                if (inst == null) { await WriteJsonAsync(res, 404, new { error = "Account not found" }); return; }
                _manager.FocusInstance(inst.AccountId);
                await WriteJsonAsync(res, 200, new { ok = true, focusedAccountId = inst.AccountId });
                return;
            }

            if (path == "/api/normal" && req.HttpMethod == "POST" && hasJson)
            {
                string target = bodyJson.TryGetProperty("target", out var t) ? (t.GetString() ?? "") : "";
                bool normal = !bodyJson.TryGetProperty("normal", out var nEl) || nEl.ValueKind != JsonValueKind.False;
                if (target.StartsWith("group:", StringComparison.OrdinalIgnoreCase))
                {
                    string grp = target["group:".Length..].Trim();
                    int idx = 0;
                    foreach (var gi in _manager.Instances.Where(i => i.Pid > 0 &&
                        (string.IsNullOrWhiteSpace(i.GroupName) ? "Default" : i.GroupName.Trim()).Equals(grp, StringComparison.OrdinalIgnoreCase)))
                    {
                        _manager.SetInstanceNormalWindow(gi.AccountId, normal, idx++);
                    }
                    await WriteJsonAsync(res, 200, new { ok = true, group = grp, normal, count = idx });
                    return;
                }
                if (target.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    int idx = 0;
                    foreach (var gi in _manager.Instances.Where(i => i.Pid > 0))
                        _manager.SetInstanceNormalWindow(gi.AccountId, normal, idx++);
                    await WriteJsonAsync(res, 200, new { ok = true, normal, count = idx });
                    return;
                }
                var inst = FindInstanceByTarget(target);
                if (inst == null) { await WriteJsonAsync(res, 404, new { error = "Account not found" }); return; }
                _manager.SetInstanceNormalWindow(inst.AccountId, normal);
                await WriteJsonAsync(res, 200, new { ok = true, accountId = inst.AccountId, normalWindow = inst.IsNormalWindow });
                return;
            }

            if (path == "/api/execute" && req.HttpMethod == "POST" && hasJson)
            {
                string target = bodyJson.TryGetProperty("target", out var t) ? (t.GetString() ?? "all") : "all";
                string code = bodyJson.TryGetProperty("code", out var c) ? (c.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(code))
                {
                    await WriteJsonAsync(res, 400, new { error = "Missing code" });
                    return;
                }

                if (target.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    int queued = _manager.EnqueueScriptForAllAllowed(code);
                    await WriteJsonAsync(res, 200, new { ok = true, queuedCount = queued });
                    return;
                }

                var inst = FindInstanceByTarget(target);
                if (inst == null) { await WriteJsonAsync(res, 404, new { error = "Target not found" }); return; }
                if (!_manager.EnqueueScriptForAccount(inst.AccountId, code, out string reason))
                {
                    await WriteJsonAsync(res, 403, new { ok = false, error = reason });
                    return;
                }
                await WriteJsonAsync(res, 200, new { ok = true, accountId = inst.AccountId, message = reason });
                return;
            }

            if (path == "/api/logs" && req.HttpMethod == "GET")
            {
                await WriteJsonAsync(res, 200, new
                {
                    watchdog = _manager.WatchdogEvents.Take(100),
                    console = _manager.ConsoleLogs.TakeLast(150)
                });
                return;
            }

            if (path == "/api/themes" && req.HttpMethod == "GET")
            {
                await WriteJsonAsync(res, 200, new
                {
                    current = _themes.CurrentTheme.Name,
                    themes = _themes.AllThemes.Select(t => new { t.Name, t.Category, t.IsLight })
                });
                return;
            }

            if (path == "/api/themes" && req.HttpMethod == "POST" && hasJson)
            {
                string name = bodyJson.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                _themes.ApplyTheme(name);
                await WriteJsonAsync(res, 200, new { ok = true, current = _themes.CurrentTheme.Name });
                return;
            }

            await WriteJsonAsync(res, 404, new { error = "Unknown endpoint", path });
        }
        catch (Exception ex)
        {
            try { await WriteJsonAsync(res, 500, new { error = ex.Message }); } catch { }
        }
    }

    private bool IsConfigAccountClean(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return false;
        long uid = body.TryGetProperty("userId", out var uidEl) && uidEl.TryGetInt64(out long u) ? u : 0;
        string? uname = body.TryGetProperty("username", out var unEl) ? unEl.GetString() : null;
        return _configStore.Config.Accounts.Any(a => a.IsCleanIsolated &&
            ((uid > 0 && a.UserId == uid) ||
             (!string.IsNullOrWhiteSpace(uname) && a.Username.Equals(uname, StringComparison.OrdinalIgnoreCase))));
    }

    private InstanceState? ResolveBridgeInstance(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return null;
        if (body.TryGetProperty("userId", out var uidEl) && uidEl.TryGetInt64(out long uid) && uid > 0)
        {
            var byId = _manager.FindByUserId(uid);
            if (byId != null) return byId;
        }
        if (body.TryGetProperty("username", out var unEl))
        {
            string? uname = unEl.GetString();
            if (!string.IsNullOrWhiteSpace(uname))
                return _manager.FindByAccountName(uname);
        }
        return null;
    }

    private List<InstanceState> ResolveTargetAccounts(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return new List<InstanceState>();
        if (target.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            return _manager.Instances
                .Where(i => {
                    var acc = _configStore.Config.Accounts.FirstOrDefault(a => a.Id == i.AccountId);
                    return acc?.Enabled != false;
                })
                .ToList();
        }
        if (target.StartsWith("group:", StringComparison.OrdinalIgnoreCase))
        {
            string grp = target["group:".Length..].Trim();
            return _manager.Instances
                .Where(i => {
                    string g = string.IsNullOrWhiteSpace(i.GroupName) ? "Default" : i.GroupName.Trim();
                    var acc = _configStore.Config.Accounts.FirstOrDefault(a => a.Id == i.AccountId);
                    return (acc?.Enabled != false) && g.Equals(grp, StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
        }
        var single = FindInstanceByTarget(target);
        return single != null ? new List<InstanceState> { single } : new List<InstanceState>();
    }

    private string? ResolveScriptFilePath(string folderKind, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var cfg = _configStore.Config;
        var exec = ExecutorDiscoveryService.GetActiveProfile(cfg);
        string baseDir = folderKind == "autoexec"
            ? (exec?.AutoexecPath ?? cfg.PotassiumAutoexecPath)
            : (exec?.ScriptsPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Potassium", "scripts"));
        if (string.IsNullOrWhiteSpace(baseDir)) return null;
        string fullBase = Path.GetFullPath(baseDir);
        string candidate = Path.GetFullPath(Path.Combine(fullBase, Path.GetFileName(fileName)));
        return candidate.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase) ? candidate : null;
    }

    private InstanceState? FindInstanceByTarget(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        if (int.TryParse(target, out int num))
            return _manager.FindByPid(num) ?? _manager.FindByUserId(num);
        return _manager.FindByAccountId(target) ?? _manager.FindByAccountName(target);
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, int statusCode, object payload)
    {
        res.StatusCode = statusCode;
        res.ContentType = "application/json; charset=utf-8";
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.OutputStream.Close();
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
    }
}
