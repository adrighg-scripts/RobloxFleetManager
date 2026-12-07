using System.IO;
using RobloxFleetManager.Models;

namespace RobloxFleetManager.Services;

public sealed class PotassiumBridgeDeployer
{
    public const string BridgeFileName = "RobloxFleetBridge_Auto.lua";

    public static string DeployBridgeScript(AppConfig config)
    {
        var targetDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeAe = ExecutorDiscoveryService.GetActiveProfile(config)?.AutoexecPath;
        if (!string.IsNullOrWhiteSpace(activeAe))
            targetDirs.Add(activeAe.Trim());
        if (!string.IsNullOrWhiteSpace(config.PotassiumAutoexecPath))
            targetDirs.Add(config.PotassiumAutoexecPath.Trim());
        if (config.ExecutorProfiles != null)
        {
            foreach (var profile in config.ExecutorProfiles)
            {
                if (!string.IsNullOrWhiteSpace(profile.AutoexecPath))
                    targetDirs.Add(profile.AutoexecPath.Trim());
            }
        }

        if (targetDirs.Count == 0)
            throw new InvalidOperationException("Active executor autoexec folder path is empty.");

        string primaryDir = targetDirs.First();
        Directory.CreateDirectory(primaryDir);
        string destPath = Path.Combine(primaryDir, BridgeFileName);

        string lua = $$"""
-- Roblox Fleet & Instance Studio Bridge (Clean-Account Isolation Enforced)
if getgenv and getgenv().__RFM_BRIDGE_RUNNING then return end
if getgenv then getgenv().__RFM_BRIDGE_RUNNING = true end

repeat task.wait(0.2) until game:IsLoaded()

local Players = game:GetService("Players")
local RunService = game:GetService("RunService")
local HttpService = game:GetService("HttpService")
local SoundService = game:GetService("SoundService")
local LogService = game:GetService("LogService")

local lp = Players.LocalPlayer or Players.PlayerAdded:Wait()
local BASE_URL = "http://127.0.0.1:{{config.ApiPort}}"

local httpReq = (type(request) == "function" and request)
    or (syn and syn.request)
    or (http and http.request)
    or (type(http_request) == "function" and http_request)

if not httpReq then return end

local function postJson(path, payload)
    local ok, res = pcall(httpReq, {
        Url = BASE_URL .. path,
        Method = "POST",
        Headers = { ["Content-Type"] = "application/json" },
        Body = HttpService:JSONEncode(payload)
    })
    if not ok or not res then return nil end
    local status = tonumber(res.StatusCode) or 0
    if status == 403 then return { isolated = true } end
    if status >= 200 and status < 300 and type(res.Body) == "string" and #res.Body > 0 then
        local dok, decoded = pcall(HttpService.JSONDecode, HttpService, res.Body)
        if dok and type(decoded) == "table" then return decoded end
    end
    return nil
end

-- Strict isolation gate: retry while Fleet manager isn't running yet, exit only if CLEAN/Never Touch
local gate = nil
while true do
    gate = postJson("/bridge/check", {
        userId = lp.UserId,
        username = lp.Name
    })
    if gate then break end
    task.wait(3)
end
if gate.isolated == true or gate.allowed == false then
    if getgenv then getgenv().__RFM_BRIDGE_RUNNING = false end
    return
end

local GuiService = game:GetService("GuiService")
local lastErrorCode = ""
local isHomeApp = (game.PlaceId == 0)

pcall(function()
    local initialErr = GuiService:GetErrorMessage()
    if type(initialErr) == "string" and initialErr ~= "" then
        lastErrorCode = initialErr
    end
    GuiService.ErrorMessageChanged:Connect(function(msg)
        if type(msg) == "string" and msg ~= "" then
            lastErrorCode = msg
        end
    end)
end)

local lastAppliedFocused = nil
local lastAppliedNormal = false
local function applyPerf(cmd)
    if type(cmd) ~= "table" then return end
    if cmd.normalMode == true then
        if not lastAppliedNormal then
            -- Restore normal Roblox graphics, 3D, audio & FPS once on entering Normal Mode, then don't override user settings
            if type(setfpscap) == "function" then
                pcall(setfpscap, 0)
            end
            pcall(function() RunService:Set3dRenderingEnabled(true) end)
            pcall(function() settings().Rendering.QualityLevel = Enum.QualityLevel.Automatic end)
            pcall(function()
                local master = SoundService:FindFirstChild("Main")
                if master and master:IsA("SoundGroup") then
                    master.Volume = 1
                end
            end)
            lastAppliedNormal = true
        end
        lastAppliedFocused = true
        return
    end

    lastAppliedNormal = false
    local focused = (cmd.focused == true)
    local targetFps = tonumber(cmd.targetFps)
    if targetFps and type(setfpscap) == "function" then
        pcall(setfpscap, targetFps)
    end
    if cmd.disable3d ~= nil then
        pcall(function() RunService:Set3dRenderingEnabled(cmd.disable3d ~= true) end)
    end
    pcall(function()
        settings().Rendering.QualityLevel = focused and Enum.QualityLevel.Automatic or Enum.QualityLevel.Level01
    end)
    if cmd.muteAudio ~= nil then
        pcall(function()
            local master = SoundService:FindFirstChild("Main")
            if master and master:IsA("SoundGroup") then
                master.Volume = cmd.muteAudio and 0 or 1
            end
        end)
    end
    lastAppliedFocused = focused
end

pcall(function()
    LogService.MessageOut:Connect(function(msg, msgType)
        if msgType == Enum.MessageType.MessageOutput or msgType == Enum.MessageType.MessageWarning or msgType == Enum.MessageType.MessageError then
            if string.find(tostring(msg), "[RFM]", 1, true) then return end
            task.spawn(postJson, "/bridge/console", {
                userId = lp.UserId,
                username = lp.Name,
                level = tostring(msgType),
                text = tostring(msg)
            })
        end
    end)
end)

task.spawn(function()
    while true do
        local okLoop, stopLoop = pcall(function()
            local okErr, curErr = pcall(function() return GuiService:GetErrorMessage() end)
            if okErr and type(curErr) == "string" and curErr ~= "" then
                lastErrorCode = curErr
            end
            local reply = postJson("/bridge/heartbeat", {
                userId = lp.UserId,
                username = lp.Name,
                placeId = game.PlaceId,
                jobId = game.JobId,
                inGame = (game.PlaceId > 0 and #lp.Name > 0),
                isHomeApp = (game.PlaceId == 0),
                errorCode = lastErrorCode
            })

            if reply and reply.isolated == true then
                -- Immediately cease all activity if user switched account to Clean mode
                if getgenv then getgenv().__RFM_BRIDGE_RUNNING = false end
                return true
            end

            if reply then
                applyPerf(reply.perf)
                if type(reply.scripts) == "table" then
                    for _, item in ipairs(reply.scripts) do
                        if type(item.code) == "string" and #item.code > 0 then
                            task.spawn(function()
                                local fn, err = loadstring(item.code)
                                if fn then
                                    local ok, rerr = pcall(fn)
                                    if not ok then
                                        postJson("/bridge/console", { userId = lp.UserId, username = lp.Name, level = "Error", text = "[RFM Script Error] " .. tostring(rerr) })
                                    end
                                else
                                    postJson("/bridge/console", { userId = lp.UserId, username = lp.Name, level = "Error", text = "[RFM Load Error] " .. tostring(err) })
                                end
                            end)
                        end
                    end
                end
                if reply.rejoinPlaceId and tonumber(reply.rejoinPlaceId) > 0 then
                    local pidTarget = tonumber(reply.rejoinPlaceId)
                    local jidTarget = type(reply.rejoinJobId) == "string" and reply.rejoinJobId or ""
                    pcall(function()
                        local ts = game:GetService("TeleportService")
                        if jidTarget ~= "" then
                            ts:TeleportToPlaceInstance(pidTarget, jidTarget, lp)
                        else
                            ts:Teleport(pidTarget, lp)
                        end
                    end)
                end
            end
            return false
        end)

        if okLoop and stopLoop == true then
            return
        end

        task.wait(2.0)
    end
end)
""";

        foreach (string dir in targetDirs)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, BridgeFileName), lua);
        }
        return destPath;
    }
}
