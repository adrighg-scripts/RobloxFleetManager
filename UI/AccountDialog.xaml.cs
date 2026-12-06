using System.Windows;
using System.Windows.Media;
using RobloxFleetManager.Models;
using RobloxFleetManager.Native;
using RobloxFleetManager.Services;

namespace RobloxFleetManager.UI;

public partial class AccountDialog : Window
{
    private readonly RobloxAuthService _auth;
    private readonly WeaoRddService _weao;
    public AccountConfig Result { get; private set; }

    public AccountDialog(AccountConfig? existing, RobloxAuthService auth, WeaoRddService weao)
    {
        InitializeComponent();
        _auth = auth;
        _weao = weao;

        Result = existing != null
            ? new AccountConfig
            {
                Id = existing.Id,
                Username = existing.Username,
                DisplayName = existing.DisplayName,
                Alias = existing.Alias,
                Description = existing.Description,
                UserId = existing.UserId,
                EncryptedCookie = existing.EncryptedCookie,
                EncryptedPassword = existing.EncryptedPassword,
                TargetPlaceId = existing.TargetPlaceId,
                PrivateServerUrl = existing.PrivateServerUrl,
                TargetJobId = existing.TargetJobId,
                PinnedVersion = existing.PinnedVersion,
                ExecutorMode = existing.ExecutorMode,
                Enabled = existing.Enabled,
                AutoStartOnLaunch = existing.AutoStartOnLaunch,
                AlwaysNormalMode = existing.AlwaysNormalMode,
                AutoRestart = existing.AutoRestart,
                GroupName = existing.GroupName,
                Notes = existing.Notes
            }
            : new AccountConfig();

        CookieBox.Text = string.IsNullOrEmpty(Result.EncryptedCookie) ? "" : DpapiHelper.UnprotectString(Result.EncryptedCookie);
        UsernameBox.Text = Result.Username;
        UserIdBox.Text = Result.UserId > 0 ? Result.UserId.ToString() : "";
        AliasBox.Text = Result.Alias;
        DescBox.Text = Result.Description;
        PlaceIdBox.Text = Result.TargetPlaceId > 0 ? Result.TargetPlaceId.ToString() : "0";
        GroupBox.Text = Result.GroupName;
        PrivateServerBox.Text = Result.PrivateServerUrl;
        if (!string.IsNullOrEmpty(Result.EncryptedPassword))
            SavedPasswordBox.Password = DpapiHelper.UnprotectString(Result.EncryptedPassword);
        AutoStartCheck.IsChecked = Result.AutoStartOnLaunch;
        AlwaysNormalCheck.IsChecked = Result.AlwaysNormalMode;
        AutoRestartCheck.IsChecked = Result.AutoRestart;

        if (Result.ExecutorMode == ExecutorAccessMode.CleanNeverTouch)
            CleanExecRadio.IsChecked = true;
        else
            AllowExecRadio.IsChecked = true;

        var choices = new List<string> { "(Use Global Default)" };
        foreach (var v in _weao.KnownVersions)
            choices.Add(v.VersionHash);
        if (!string.IsNullOrWhiteSpace(Result.PinnedVersion) && !choices.Contains(Result.PinnedVersion))
            choices.Add(Result.PinnedVersion);

        VersionCombo.ItemsSource = choices;
        VersionCombo.SelectedItem = string.IsNullOrWhiteSpace(Result.PinnedVersion) ? "(Use Global Default)" : Result.PinnedVersion;
    }

    private async void ValidateCookie_Click(object sender, RoutedEventArgs e)
    {
        ValidateStatusLbl.Text = "Validating cookie with Roblox...";
        ValidateStatusLbl.Foreground = (Brush)Application.Current.Resources["TextMuted"];

        var info = await _auth.ValidateCookieAsync(CookieBox.Text);
        if (info.Valid)
        {
            UsernameBox.Text = info.Username;
            UserIdBox.Text = info.UserId.ToString();
            Result.DisplayName = info.DisplayName;
            ValidateStatusLbl.Text = $"Valid: {info.Username} (ID {info.UserId})";
            ValidateStatusLbl.Foreground = (Brush)Application.Current.Resources["StatusSuccess"];
        }
        else
        {
            ValidateStatusLbl.Text = $"Invalid cookie: {info.Error}";
            ValidateStatusLbl.Foreground = (Brush)Application.Current.Resources["StatusDanger"];
        }
    }

    private void OpenBrowserLogin_Click(object sender, RoutedEventArgs e)
    {
        var bw = new BrowserLoginWindow(_auth, captureLoginMode: true, accountKey: Result.Id, rememberPassword: true) { Owner = this };
        if (bw.ShowDialog() == true && !string.IsNullOrEmpty(bw.CapturedCookie))
        {
            CookieBox.Text = bw.CapturedCookie;
            if (!string.IsNullOrEmpty(bw.CapturedPassword))
                SavedPasswordBox.Password = bw.CapturedPassword;
            if (bw.CapturedInfo != null && bw.CapturedInfo.Valid)
            {
                UsernameBox.Text = bw.CapturedInfo.Username;
                UserIdBox.Text = bw.CapturedInfo.UserId.ToString();
                Result.DisplayName = bw.CapturedInfo.DisplayName;
                ValidateStatusLbl.Text = $"Browser Login Captured: {bw.CapturedInfo.Username} (ID {bw.CapturedInfo.UserId})";
                ValidateStatusLbl.Foreground = (Brush)Application.Current.Resources["StatusSuccess"];
            }
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string cleanCookie = RobloxAuthService.CleanCookie(CookieBox.Text);
        if (!string.IsNullOrEmpty(cleanCookie))
            Result.EncryptedCookie = DpapiHelper.ProtectString(cleanCookie);

        string rawPass = SavedPasswordBox.Password;
        Result.EncryptedPassword = string.IsNullOrEmpty(rawPass) ? string.Empty : DpapiHelper.ProtectString(rawPass);

        Result.Username = UsernameBox.Text.Trim();
        Result.Alias = AliasBox.Text.Trim();
        Result.Description = DescBox.Text.Trim();
        _ = long.TryParse(UserIdBox.Text.Trim(), out long uid);
        Result.UserId = uid;
        _ = long.TryParse(PlaceIdBox.Text.Trim(), out long place);
        Result.TargetPlaceId = place;
        Result.GroupName = string.IsNullOrWhiteSpace(GroupBox.Text) ? "Default" : GroupBox.Text.Trim();
        Result.PrivateServerUrl = PrivateServerBox.Text.Trim();
        Result.AutoStartOnLaunch = AutoStartCheck.IsChecked == true;
        Result.AlwaysNormalMode = AlwaysNormalCheck.IsChecked == true;
        Result.AutoRestart = AutoRestartCheck.IsChecked == true;
        Result.ExecutorMode = CleanExecRadio.IsChecked == true
            ? ExecutorAccessMode.CleanNeverTouch
            : ExecutorAccessMode.AllowExecutor;

        string? selectedVer = VersionCombo.SelectedItem?.ToString();
        Result.PinnedVersion = (selectedVer == null || selectedVer.StartsWith('(')) ? "" : selectedVer;

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
