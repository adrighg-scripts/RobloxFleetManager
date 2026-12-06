using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace RobloxFleetManager.Services;

public sealed class RobloxTokenExpiredException : InvalidOperationException
{
    public RobloxTokenExpiredException(string message) : base(message) { }
}

public sealed record RobloxCookieInfo(bool Valid, long UserId, string Username, string DisplayName, string Error);

public sealed record FollowTargetResult(
    bool Found,
    long TargetUserId,
    string TargetUsername,
    long PlaceId,
    string JobId,
    int PresenceType,
    string LastLocation,
    string Error);

public sealed class RobloxAuthService
{
    public async Task<RobloxCookieInfo> ValidateCookieAsync(string cookie, CancellationToken ct = default)
    {
        cookie = CleanCookie(cookie);
        if (string.IsNullOrWhiteSpace(cookie))
            return new RobloxCookieInfo(false, 0, "", "", "Empty cookie");

        try
        {
            using var handler = new HttpClientHandler { UseCookies = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://users.roblox.com/v1/users/authenticated");
            req.Headers.TryAddWithoutValidation("Cookie", $".ROBLOSECURITY={cookie}");
            req.Headers.TryAddWithoutValidation("User-Agent", "Roblox/WinInet");

            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
                return new RobloxCookieInfo(false, 0, "", "", $"HTTP {(int)res.StatusCode}");

            string body = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            long id = root.GetProperty("id").GetInt64();
            string name = root.GetProperty("name").GetString() ?? "";
            string disp = root.TryGetProperty("displayName", out var d) ? (d.GetString() ?? name) : name;
            return new RobloxCookieInfo(true, id, name, disp, "");
        }
        catch (Exception ex)
        {
            return new RobloxCookieInfo(false, 0, "", "", ex.Message);
        }
    }

    public async Task<string> ResolvePlaceNameAsync(long placeId, CancellationToken ct = default)
    {
        if (placeId <= 0) return string.Empty;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            string uJson = await client.GetStringAsync($"https://apis.roblox.com/universes/v1/places/{placeId}/universe", ct);
            using var uDoc = JsonDocument.Parse(uJson);
            if (!uDoc.RootElement.TryGetProperty("universeId", out var uidEl) || !uidEl.TryGetInt64(out long universeId))
                return string.Empty;

            string gJson = await client.GetStringAsync($"https://games.roblox.com/v1/games?universeIds={universeId}", ct);
            using var gDoc = JsonDocument.Parse(gJson);
            if (gDoc.RootElement.TryGetProperty("data", out var data) && data.GetArrayLength() > 0)
                return data[0].TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
        }
        catch { }
        return string.Empty;
    }

    public async Task<FollowTargetResult> ResolveFollowTargetAsync(string username, string? observerCookie = null, CancellationToken ct = default)
    {
        username = username.Trim();
        if (string.IsNullOrWhiteSpace(username))
            return new FollowTargetResult(false, 0, "", 0, "", 0, "", "Missing username");

        try
        {
            using var handler = new HttpClientHandler { UseCookies = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };

            // 1. Resolve username -> UserId
            string userPayload = JsonSerializer.Serialize(new { usernames = new[] { username }, excludeBannedUsers = false });
            using var uReq = new HttpRequestMessage(HttpMethod.Post, "https://users.roblox.com/v1/usernames/users")
            {
                Content = new StringContent(userPayload, Encoding.UTF8, "application/json")
            };
            using var uRes = await client.SendAsync(uReq, ct);
            if (!uRes.IsSuccessStatusCode)
                return new FollowTargetResult(false, 0, username, 0, "", 0, "", $"User lookup HTTP {(int)uRes.StatusCode}");

            using var uDoc = JsonDocument.Parse(await uRes.Content.ReadAsStringAsync(ct));
            if (!uDoc.RootElement.TryGetProperty("data", out var uData) || uData.GetArrayLength() == 0)
                return new FollowTargetResult(false, 0, username, 0, "", 0, "", $"User '{username}' not found");

            var firstUser = uData[0];
            long targetUserId = firstUser.GetProperty("id").GetInt64();
            string resolvedName = firstUser.TryGetProperty("name", out var nm) ? (nm.GetString() ?? username) : username;

            // 2. Query Presence for live PlaceId + JobId (if visible to observer)
            long placeId = 0;
            string jobId = "";
            int presType = 0;
            string loc = "";

            string presPayload = JsonSerializer.Serialize(new { userIds = new[] { targetUserId } });
            using var pReq = new HttpRequestMessage(HttpMethod.Post, "https://presence.roblox.com/v1/presence/users")
            {
                Content = new StringContent(presPayload, Encoding.UTF8, "application/json")
            };
            string cleanObs = CleanCookie(observerCookie ?? "");
            if (!string.IsNullOrEmpty(cleanObs))
                pReq.Headers.TryAddWithoutValidation("Cookie", $".ROBLOSECURITY={cleanObs}");

            using var pRes = await client.SendAsync(pReq, ct);
            if (pRes.IsSuccessStatusCode)
            {
                using var pDoc = JsonDocument.Parse(await pRes.Content.ReadAsStringAsync(ct));
                if (pDoc.RootElement.TryGetProperty("userPresences", out var ups) && ups.GetArrayLength() > 0)
                {
                    var pr = ups[0];
                    presType = pr.TryGetProperty("userPresenceType", out var pt) ? pt.GetInt32() : 0;
                    loc = pr.TryGetProperty("lastLocation", out var ll) ? (ll.GetString() ?? "") : "";
                    if (pr.TryGetProperty("placeId", out var pl) && pl.ValueKind == JsonValueKind.Number)
                        placeId = pl.GetInt64();
                    if (pr.TryGetProperty("gameId", out var gi) && gi.ValueKind == JsonValueKind.String)
                        jobId = gi.GetString() ?? "";
                }
            }

            return new FollowTargetResult(true, targetUserId, resolvedName, placeId, jobId, presType, loc, "");
        }
        catch (Exception ex)
        {
            return new FollowTargetResult(false, 0, username, 0, "", 0, "", ex.Message);
        }
    }

    public async Task<string> FetchAuthTicketAsync(string cookie, CancellationToken ct = default)
    {
        cookie = CleanCookie(cookie);
        if (string.IsNullOrWhiteSpace(cookie))
            throw new InvalidOperationException("Account has no valid .ROBLOSECURITY cookie.");

        using var handler = new HttpClientHandler { UseCookies = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };

        string? csrf = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://auth.roblox.com/v1/authentication-ticket");
            req.Content = new StringContent(string.Empty);
            req.Headers.TryAddWithoutValidation("Cookie", $".ROBLOSECURITY={cookie}");
            req.Headers.TryAddWithoutValidation("Referer", "https://www.roblox.com/");
            req.Headers.TryAddWithoutValidation("Origin", "https://www.roblox.com");
            req.Headers.TryAddWithoutValidation("User-Agent", "Roblox/WinInet");
            if (!string.IsNullOrEmpty(csrf))
                req.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", csrf);

            using var res = await client.SendAsync(req, ct);
            if (res.StatusCode == HttpStatusCode.Forbidden && res.Headers.TryGetValues("X-CSRF-TOKEN", out var tokens))
            {
                csrf = tokens.FirstOrDefault();
                continue;
            }

            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new RobloxTokenExpiredException($"Cookie/Token expired or invalid (HTTP {(int)res.StatusCode})");

            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException($"Auth ticket request failed: HTTP {(int)res.StatusCode}");

            if (res.Headers.TryGetValues("rbx-authentication-ticket", out var ticketVals))
            {
                string? ticket = ticketVals.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(ticket)) return ticket;
            }
            throw new RobloxTokenExpiredException("Missing rbx-authentication-ticket header (cookie/token expired).");
        }

        throw new RobloxTokenExpiredException("Failed to retrieve Roblox authentication ticket after CSRF retry.");
    }

    public static bool IsExpiredTokenMessage(string? msg)
    {
        if (string.IsNullOrWhiteSpace(msg)) return false;
        return msg.Contains("expired token", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("token expired", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("token has expired", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("security token", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("authentication token", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("authentication failed", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("invalid token", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("cookie/token expired", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("missing rbx-authentication-ticket", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("reauthenticate", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("invalid cookie", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("http 401", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("http 403", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("error code: 291", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("error code: 292", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("error code: 403", StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildPlaceLauncherUrl(
        long placeId,
        string? privateServerUrl = null,
        string? jobId = null,
        long followUserId = 0,
        long browserTrackerId = 0)
    {
        long trackerId = browserTrackerId > 0
            ? browserTrackerId
            : Random.Shared.NextInt64(10_000_000_000L, 99_999_999_999L);

        if (followUserId > 0 && placeId <= 0 && string.IsNullOrWhiteSpace(jobId))
        {
            return $"https://assetgame.roblox.com/game/PlaceLauncher.ashx?request=RequestFollowUser&browserTrackerId={trackerId}&userId={followUserId}";
        }

        if (!string.IsNullOrWhiteSpace(privateServerUrl))
        {
            string trimmed = privateServerUrl.Trim();
            int idx = trimmed.IndexOf("privateServerLinkCode=", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string code = trimmed[(idx + "privateServerLinkCode=".Length)..].Split('&')[0];
                return $"https://assetgame.roblox.com/game/PlaceLauncher.ashx?request=RequestPrivateGame&placeId={placeId}&linkCode={Uri.EscapeDataString(code)}&browserTrackerId={trackerId}";
            }
            if (trimmed.StartsWith("https://assetgame.roblox.com/", StringComparison.OrdinalIgnoreCase))
                return trimmed;
        }

        if (!string.IsNullOrWhiteSpace(jobId))
        {
            return $"https://assetgame.roblox.com/game/PlaceLauncher.ashx?request=RequestGameJob&browserTrackerId={trackerId}&placeId={placeId}&gameId={Uri.EscapeDataString(jobId.Trim())}&isPlayTogetherGame=false";
        }

        return $"https://assetgame.roblox.com/game/PlaceLauncher.ashx?request=RequestGame&browserTrackerId={trackerId}&placeId={placeId}&isPlayTogetherGame=false";
    }

    public static string CleanCookie(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = raw.Trim();
        if (s.StartsWith(".ROBLOSECURITY=", StringComparison.OrdinalIgnoreCase))
            s = s[".ROBLOSECURITY=".Length..].Trim();
        return s.Trim('"', '\'');
    }
}
