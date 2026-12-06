using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using RobloxFleetManager.Services;

namespace RobloxFleetManager.UI;

public partial class BrowserLoginWindow : Window
{
    private readonly RobloxAuthService _auth;
    private readonly bool _captureLoginMode;
    private readonly string? _preInjectCookie;
    private readonly string? _autoUsername;
    private readonly string? _autoPassword;
    private readonly bool _autoSubmitLogin;
    private readonly bool _rememberPassword;
    private readonly string _profileFolder;
    private readonly DispatcherTimer _cookiePollTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private bool _checkingCookie;
    private bool _autoFillStarted;
    private bool _autoCloseDone;

    public event Action<string, RobloxCookieInfo>? AccountCaptured;

    public string CapturedCookie { get; private set; } = string.Empty;
    public string CapturedPassword { get; private set; } = string.Empty;
    public RobloxCookieInfo? CapturedInfo { get; private set; }

    public BrowserLoginWindow(
        RobloxAuthService auth,
        bool captureLoginMode,
        string accountKey,
        string? preInjectCookie = null,
        string? targetUrl = null,
        string? autoUsername = null,
        string? autoPassword = null,
        bool autoSubmitLogin = true,
        bool rememberPassword = false)
    {
        InitializeComponent();
        _auth = auth;
        _captureLoginMode = captureLoginMode;
        _preInjectCookie = preInjectCookie;
        _autoUsername = autoUsername;
        _autoPassword = autoPassword;
        _autoSubmitLogin = autoSubmitLogin;
        _rememberPassword = rememberPassword;

        string folderName = _captureLoginMode
            ? "Login_" + Guid.NewGuid().ToString("N")[..8]
            : "Acc_" + SanitizeFileName(accountKey);

        _profileFolder = Path.Combine(ConfigStore.AppDataDir, "BrowserCache", folderName);
        Directory.CreateDirectory(_profileFolder);

        bool hasAuto = _captureLoginMode && !string.IsNullOrWhiteSpace(_autoUsername);
        Title = hasAuto
            ? $"Roblox Auto-Login - {_autoUsername}"
            : (_captureLoginMode ? "Add Account - Open Browser Login" : $"Roblox Browser - {accountKey}");
        TitleBadgeLbl.Text = hasAuto
            ? $"AUTO-LOGIN: {_autoUsername}"
            : (_captureLoginMode ? "ADD ACCOUNT (BROWSER LOGIN)" : $"SESSION: {accountKey}");
        StatusLbl.Text = hasAuto
            ? $"  · Auto-filling {_autoUsername}... (complete verification/2FA if asked)"
            : (_captureLoginMode
                ? "  · Log in on roblox.com — cookie is captured automatically!"
                : "  · Isolated browser profile with account cookie loaded");

        Loaded += async (_, _) => await InitWebViewAsync(targetUrl);
        Closing += (_, _) =>
        {
            _cookiePollTimer.Stop();
            BrowserView.Dispose();
            if (_captureLoginMode)
            {
                try { Directory.Delete(_profileFolder, true); } catch { }
            }
        };
    }

    private async Task InitWebViewAsync(string? targetUrl)
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, _profileFolder);
            await BrowserView.EnsureCoreWebView2Async(env);

            if (!_captureLoginMode && !string.IsNullOrWhiteSpace(_preInjectCookie))
            {
                string clean = RobloxAuthService.CleanCookie(_preInjectCookie);
                var cookie = BrowserView.CoreWebView2.CookieManager.CreateCookie(".ROBLOSECURITY", clean, ".roblox.com", "/");
                cookie.IsHttpOnly = true;
                cookie.IsSecure = true;
                cookie.Expires = DateTime.UtcNow.AddYears(1);
                BrowserView.CoreWebView2.CookieManager.AddOrUpdateCookie(cookie);
            }

            string url = !string.IsNullOrWhiteSpace(targetUrl)
                ? targetUrl
                : (_captureLoginMode ? "https://www.roblox.com/login" : "https://www.roblox.com/home");

            BrowserView.CoreWebView2.Navigate(url);

            if (_captureLoginMode)
            {
                if (_rememberPassword)
                {
                    BrowserView.CoreWebView2.WebMessageReceived += (_, msgArgs) =>
                    {
                        try
                        {
                            string src = BrowserView.CoreWebView2?.Source ?? string.Empty;
                            if (!src.Contains("roblox.com", StringComparison.OrdinalIgnoreCase)) return;
                            using var doc = JsonDocument.Parse(msgArgs.WebMessageAsJson);
                            if (doc.RootElement.TryGetProperty("kind", out var kEl) &&
                                kEl.GetString() == "rfm_pass" &&
                                doc.RootElement.TryGetProperty("password", out var pEl))
                            {
                                string p = pEl.GetString() ?? string.Empty;
                                if (!string.IsNullOrEmpty(p))
                                    CapturedPassword = p;
                            }
                        }
                        catch { }
                    };
                }

                BrowserView.CoreWebView2.NavigationCompleted += async (_, args) =>
                {
                    if (!args.IsSuccess) return;
                    if (_rememberPassword)
                        await AttachPasswordCaptureListenerAsync();
                    if (!string.IsNullOrWhiteSpace(_autoUsername) && !string.IsNullOrEmpty(_autoPassword) && !_autoFillStarted)
                        await TryAutoFillLoginAsync();
                };

                _cookiePollTimer.Tick += async (_, _) => await CheckCapturedCookieAsync(autoClose: true);
                _cookiePollTimer.Start();
            }
        }
        catch (Exception ex)
        {
            StatusLbl.Text = "  · WebView2 Error: " + ex.Message;
        }
    }

    private async Task AttachPasswordCaptureListenerAsync()
    {
        if (BrowserView.CoreWebView2 == null) return;
        string currentUrl = BrowserView.CoreWebView2.Source ?? string.Empty;
        if (!currentUrl.Contains("/login", StringComparison.OrdinalIgnoreCase)) return;

        const string hookScript = """
            (function() {
                if (window.__rfmPassHooked) return;
                window.__rfmPassHooked = true;
                function report() {
                    const pEl = document.querySelector('#login-password, input[name="password"], input[type="password"]');
                    if (pEl && pEl.value) {
                        window.chrome?.webview?.postMessage({ kind: 'rfm_pass', password: pEl.value });
                    }
                }
                document.addEventListener('input', report, true);
                document.addEventListener('change', report, true);
                document.addEventListener('submit', report, true);
                document.addEventListener('click', function(ev) {
                    if (ev.target && ev.target.closest && ev.target.closest('#login-button, button[type="submit"], button.login-button')) {
                        report();
                    }
                }, true);
            })();
            """;
        try { await BrowserView.CoreWebView2.ExecuteScriptAsync(hookScript); } catch { }
    }

    private async Task TryAutoFillLoginAsync()
    {
        if (_autoFillStarted || BrowserView.CoreWebView2 == null) return;
        string currentUrl = BrowserView.CoreWebView2.Source ?? string.Empty;
        if (!currentUrl.Contains("/login", StringComparison.OrdinalIgnoreCase)) return;

        _autoFillStarted = true;
        string userJson = JsonSerializer.Serialize(_autoUsername ?? string.Empty);
        string passJson = JsonSerializer.Serialize(_autoPassword ?? string.Empty);
        string submitFlag = _autoSubmitLogin ? "true" : "false";

        string script = $$"""
            (function(u, p, autoSubmit) {
                if (window.__rfmFilled) return 'ALREADY';
                const uEl = document.querySelector('#login-username, input[name="username"], input[autocomplete="username"]');
                const pEl = document.querySelector('#login-password, input[name="password"], input[type="password"]');
                if (!uEl || !pEl) return 'NO_INPUTS';
                const desc = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value');
                function setNative(el, val) {
                    el.focus();
                    if (desc && desc.set) desc.set.call(el, val);
                    else el.value = val;
                    el.dispatchEvent(new Event('input', { bubbles: true }));
                    el.dispatchEvent(new Event('change', { bubbles: true }));
                }
                setNative(uEl, u);
                setNative(pEl, p);
                window.__rfmFilled = true;
                if (autoSubmit) {
                    setTimeout(function() {
                        const btn = document.querySelector('#login-button, button[type="submit"], button.login-button');
                        if (btn && !btn.disabled) btn.click();
                    }, 350);
                }
                return 'FILLED';
            })({{userJson}}, {{passJson}}, {{submitFlag}});
            """;

        for (int attempt = 0; attempt < 15 && !_autoCloseDone; attempt++)
        {
            try
            {
                if (BrowserView.CoreWebView2 == null) return;
                string res = await BrowserView.CoreWebView2.ExecuteScriptAsync(script);
                if (res.Contains("FILLED", StringComparison.Ordinal) || res.Contains("ALREADY", StringComparison.Ordinal))
                {
                    StatusLbl.Text = _autoSubmitLogin
                        ? $"  · Submitted {_autoUsername} — waiting for session cookie (complete 2FA/verify if shown)"
                        : $"  · Filled {_autoUsername} — click Log In to continue";
                    return;
                }
            }
            catch
            {
                return;
            }
            await Task.Delay(500);
        }
    }

    private async Task CheckCapturedCookieAsync(bool autoClose)
    {
        if (_checkingCookie || BrowserView.CoreWebView2 == null) return;
        _checkingCookie = true;
        try
        {
            var cookies = await BrowserView.CoreWebView2.CookieManager.GetCookiesAsync("https://www.roblox.com");
            var sec = cookies.FirstOrDefault(c => c.Name.Equals(".ROBLOSECURITY", StringComparison.OrdinalIgnoreCase));
            if (sec == null || string.IsNullOrWhiteSpace(sec.Value)) return;

            var info = await _auth.ValidateCookieAsync(sec.Value);
            if (info.Valid && !_autoCloseDone)
            {
                _autoCloseDone = true;
                _cookiePollTimer.Stop();
                CapturedCookie = sec.Value;
                CapturedInfo = info;
                StatusLbl.Text = $"  · Captured {info.Username} (ID {info.UserId})!";
                AccountCaptured?.Invoke(sec.Value, info);
                if (autoClose)
                {
                    try { DialogResult = true; } catch { }
                    Close();
                }
            }
        }
        catch { }
        finally
        {
            _checkingCookie = false;
        }
    }

    private void HomeNav_Click(object sender, RoutedEventArgs e)
    {
        if (BrowserView.CoreWebView2 != null)
            BrowserView.CoreWebView2.Navigate("https://www.roblox.com/home");
    }

    private async void GrabCookie_Click(object sender, RoutedEventArgs e)
    {
        await CheckCapturedCookieAsync(autoClose: true);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        try { DialogResult = !string.IsNullOrEmpty(CapturedCookie); } catch { }
        Close();
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "default" : name;
    }
}
