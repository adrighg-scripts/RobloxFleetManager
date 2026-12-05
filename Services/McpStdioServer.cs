using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace RobloxFleetManager.Services;

/// <summary>
/// Runs as a stdio MCP Server (`RobloxFleetManager.exe --mcp [port]`) so Antigravity
/// has direct tool control over running instances, WEAO versions, focus/grid, and scripts.
/// </summary>
public static class McpStdioServer
{
    public static async Task<int> RunAsync(int port)
    {
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(60) };
        using var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };

        while (true)
        {
            string? line = await reader.ReadLineAsync();
            if (line == null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;

            JsonElement req;
            try
            {
                using var doc = JsonDocument.Parse(line);
                req = doc.RootElement.Clone();
            }
            catch
            {
                continue;
            }

            string method = req.TryGetProperty("method", out var m) ? (m.GetString() ?? "") : "";
            JsonElement? id = req.TryGetProperty("id", out var idEl) ? idEl.Clone() : null;

            if (method == "notifications/initialized" || id == null)
                continue;

            object resultObj;
            bool isErr = false;

            try
            {
                resultObj = method switch
                {
                    "initialize" => new
                    {
                        protocolVersion = "2024-11-05",
                        capabilities = new { tools = new { } },
                        serverInfo = new { name = "roblox-fleet-manager", version = "1.0.0" }
                    },
                    "tools/list" => new { tools = GetToolDefinitions() },
                    "tools/call" => await HandleToolCallAsync(http, req.GetProperty("params")),
                    _ => new { error = $"Unsupported method: {method}" }
                };
            }
            catch (Exception ex)
            {
                isErr = true;
                resultObj = new { code = -32000, message = ex.Message };
            }

            object envelope = isErr
                ? new { jsonrpc = "2.0", id, error = resultObj }
                : new { jsonrpc = "2.0", id, result = resultObj };

            await writer.WriteLineAsync(JsonSerializer.Serialize(envelope));
        }
        return 0;
    }

    private static object[] GetToolDefinitions() => new object[]
    {
        new {
            name = "list_instances",
            description = "List all configured & running Roblox instances with PID, AccountName, Uptime, RAM, CPU, Version, ExecutorMode, ExecutorStatus, PlaceId.",
            inputSchema = new { type = "object", properties = new { } }
        },
        new {
            name = "get_fleet_status",
            description = "Get overall fleet RAM/CPU totals, internet online status, current theme, and WEAO Roblox/Potassium status.",
            inputSchema = new { type = "object", properties = new { } }
        },
        new {
            name = "get_weao_versions",
            description = "Fetch current/past Roblox Windows versions and Potassium live status from WEAO.",
            inputSchema = new { type = "object", properties = new { refresh = new { type = "boolean" } } }
        },
        new {
            name = "download_roblox_version",
            description = "Download and install a specific Roblox Windows version hash via Roblox CDN / rdd.weao.gg mapping.",
            inputSchema = new {
                type = "object",
                properties = new { versionHash = new { type = "string", description = "Roblox deployment hash like version-a6be0dc9d0dd480e" } },
                required = new[] { "versionHash" }
            }
        },
        new {
            name = "launch_account",
            description = "Start a configured Roblox account instance embedded inside Fleet Manager (optional override placeId, jobId, or followUserId).",
            inputSchema = new {
                type = "object",
                properties = new {
                    target = new { type = "string", description = "Account ID or username" },
                    placeId = new { type = "integer" },
                    jobId = new { type = "string" },
                    followUserId = new { type = "integer" }
                },
                required = new[] { "target" }
            }
        },
        new {
            name = "stop_account",
            description = "Stop a running Roblox instance cleanly.",
            inputSchema = new {
                type = "object",
                properties = new { target = new { type = "string", description = "PID, Account ID, or username" } },
                required = new[] { "target" }
            }
        },
        new {
            name = "restart_account",
            description = "Kill and restart an instance into its target game.",
            inputSchema = new {
                type = "object",
                properties = new { target = new { type = "string", description = "PID, Account ID, or username" } },
                required = new[] { "target" }
            }
        },
        new {
            name = "focus_instance",
            description = "Enlarge an embedded instance inside the app viewport (or pass 'none' to return it to the mini-grid).",
            inputSchema = new {
                type = "object",
                properties = new { target = new { type = "string", description = "PID, Account ID, username, or 'none'" } },
                required = new[] { "target" }
            }
        },
        new {
            name = "execute_script",
            description = "Execute Luau code on a specific executor-allowed instance or 'all' allowed instances. Strictly blocked for Clean / Never Touch accounts.",
            inputSchema = new {
                type = "object",
                properties = new {
                    target = new { type = "string", description = "PID, Account ID, username, or 'all'" },
                    code = new { type = "string", description = "Luau source code" }
                },
                required = new[] { "target", "code" }
            }
        },
        new {
            name = "read_logs",
            description = "Read recent watchdog recovery events and Roblox executor console logs.",
            inputSchema = new { type = "object", properties = new { } }
        },
        new {
            name = "set_theme",
            description = "Switch the active Potassium-style UI theme live.",
            inputSchema = new {
                type = "object",
                properties = new { name = new { type = "string", description = "Theme name e.g. 'Potassium Dark', 'Catppuccin Mocha', 'Dracula', 'Nord'" } },
                required = new[] { "name" }
            }
        }
    };

    private static async Task<object> HandleToolCallAsync(HttpClient http, JsonElement p)
    {
        string toolName = p.GetProperty("name").GetString() ?? "";
        JsonElement args = p.TryGetProperty("arguments", out var a) ? a : default;

        string responseText = toolName switch
        {
            "list_instances" => await http.GetStringAsync("/api/instances"),
            "get_fleet_status" => await http.GetStringAsync("/api/status"),
            "get_weao_versions" => await http.GetStringAsync(
                args.ValueKind == JsonValueKind.Object && args.TryGetProperty("refresh", out var r) && r.ValueKind == JsonValueKind.True
                    ? "/api/weao?refresh=1" : "/api/weao"),
            "download_roblox_version" => await PostAsync(http, "/api/weao/download", args),
            "launch_account" => await PostAsync(http, "/api/launch", args),
            "stop_account" => await PostAsync(http, "/api/stop", args),
            "restart_account" => await PostAsync(http, "/api/restart", args),
            "focus_instance" => await PostAsync(http, "/api/focus", args),
            "execute_script" => await PostAsync(http, "/api/execute", args),
            "read_logs" => await http.GetStringAsync("/api/logs"),
            "set_theme" => await PostAsync(http, "/api/themes", args),
            _ => JsonSerializer.Serialize(new { error = $"Unknown tool: {toolName}" })
        };

        return new
        {
            content = new[] { new { type = "text", text = responseText } }
        };
    }

    private static async Task<string> PostAsync(HttpClient http, string path, JsonElement args)
    {
        string json = args.ValueKind == JsonValueKind.Undefined ? "{}" : args.GetRawText();
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var res = await http.PostAsync(path, content);
        return await res.Content.ReadAsStringAsync();
    }
}
