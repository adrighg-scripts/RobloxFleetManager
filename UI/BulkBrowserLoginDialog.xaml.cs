using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace RobloxFleetManager.UI;

public sealed record BulkLoginCredential(string Username, string Password);

public partial class BulkBrowserLoginDialog : Window
{
    public List<BulkLoginCredential> ParsedCredentials { get; private set; } = new();
    public bool AutoSubmitLogin { get; private set; } = true;
    public bool TileWindows { get; private set; } = true;
    public bool OpenManualBlank { get; private set; }

    public BulkBrowserLoginDialog()
    {
        InitializeComponent();
        AccountsTextBox.Focus();
    }

    private void AccountsTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        string raw = AccountsTextBox.Text ?? string.Empty;
        PlaceholderText.Visibility = string.IsNullOrEmpty(raw) ? Visibility.Visible : Visibility.Collapsed;

        var (valid, invalidCount) = ParseLines(raw);
        StartBtn.IsEnabled = valid.Count > 0;
        StartBtn.Content = $"Open Login Browsers ({valid.Count})";

        if (invalidCount > 0)
        {
            CountBadgeLbl.Text = $"{valid.Count} valid · {invalidCount} invalid line(s) (need user:pass)";
            CountBadgeLbl.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "StatusWarning");
        }
        else
        {
            CountBadgeLbl.Text = $"{valid.Count} account(s) ready";
            CountBadgeLbl.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
                valid.Count > 0 ? "StatusSuccess" : "TextMuted");
        }
    }

    private static (List<BulkLoginCredential> valid, int invalidCount) ParseLines(string text)
    {
        var list = new List<BulkLoginCredential>();
        int invalid = 0;

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line)) continue;

            int sep = line.IndexOf(':');
            if (sep <= 0 || sep >= line.Length - 1)
            {
                invalid++;
                continue;
            }

            string user = line[..sep].Trim();
            string pass = line[(sep + 1)..]; // preserve special chars/spaces inside password
            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(pass))
            {
                invalid++;
                continue;
            }

            list.Add(new BulkLoginCredential(user, pass));
        }

        return (list, invalid);
    }

    private void LoadTxt_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "Select Accounts .txt File (username:password per line)",
            Filter = "Text Files (*.txt)|*.txt|All Files (*.*)|*.*"
        };
        if (ofd.ShowDialog(this) == true)
        {
            try
            {
                string content = File.ReadAllText(ofd.FileName);
                AccountsTextBox.Text = string.IsNullOrWhiteSpace(AccountsTextBox.Text)
                    ? content
                    : AccountsTextBox.Text.TrimEnd() + Environment.NewLine + content;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not read file: " + ex.Message, "Import Error",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        AccountsTextBox.Clear();
        AccountsTextBox.Focus();
    }

    private void ManualBlank_Click(object sender, RoutedEventArgs e)
    {
        OpenManualBlank = true;
        DialogResult = true;
        Close();
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        var (valid, invalid) = ParseLines(AccountsTextBox.Text ?? string.Empty);
        if (valid.Count == 0)
        {
            MessageBox.Show(this, "Please enter at least one valid line in username:password format.",
                "No Accounts", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (invalid > 0)
        {
            var res = MessageBox.Show(this,
                $"{invalid} line(s) are not in username:password format and will be skipped.\nContinue with {valid.Count} valid account(s)?",
                "Confirm Accounts", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (res != MessageBoxResult.Yes) return;
        }

        ParsedCredentials = valid;
        AutoSubmitLogin = AutoSubmitChk.IsChecked == true;
        TileWindows = TileWindowsChk.IsChecked == true;
        OpenManualBlank = false;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
