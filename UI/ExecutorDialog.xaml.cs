using System.IO;
using System.Windows;
using Microsoft.Win32;
using RobloxFleetManager.Models;

namespace RobloxFleetManager.UI;

public partial class ExecutorDialog : Window
{
    public ExecutorProfile Result { get; private set; }

    public ExecutorDialog(ExecutorProfile? existing = null)
    {
        InitializeComponent();

        Result = existing != null
            ? new ExecutorProfile
            {
                Id = existing.Id,
                Name = existing.Name,
                ExePath = existing.ExePath,
                ProcessName = existing.ProcessName,
                AutoexecPath = existing.AutoexecPath,
                ScriptsPath = existing.ScriptsPath,
                WeaoSlug = existing.WeaoSlug,
                IsCustom = existing.IsCustom
            }
            : new ExecutorProfile { IsCustom = true };

        NameBox.Text = Result.Name;
        ProcessBox.Text = Result.ProcessName;
        ExePathBox.Text = Result.ExePath;
        AutoexecBox.Text = Result.AutoexecPath;
        ScriptsBox.Text = Result.ScriptsPath;

        WeaoSlugCombo.ItemsSource = new[]
        {
            "", "potassium", "wave", "seliware", "solara", "xeno",
            "velocity", "swift", "bunni", "volcano", "zenith", "awp", "sirhurt"
        };
        WeaoSlugCombo.Text = Result.WeaoSlug;
    }

    private void BrowseExe_Click(object s, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "Select Executor Executable (.exe)",
            Filter = "Executable (*.exe)|*.exe|All Files (*.*)|*.*"
        };
        if (ofd.ShowDialog() != true) return;

        ExePathBox.Text = ofd.FileName;
        string stem = Path.GetFileNameWithoutExtension(ofd.FileName);
        if (string.IsNullOrWhiteSpace(NameBox.Text))
            NameBox.Text = stem;
        if (string.IsNullOrWhiteSpace(ProcessBox.Text))
            ProcessBox.Text = stem;
        if (string.IsNullOrWhiteSpace(WeaoSlugCombo.Text))
            WeaoSlugCombo.Text = stem.ToLowerInvariant();

        string? exeDir = Path.GetDirectoryName(ofd.FileName);
        if (!string.IsNullOrEmpty(exeDir))
        {
            string aeCandidate = Path.Combine(exeDir, "autoexec");
            if (string.IsNullOrWhiteSpace(AutoexecBox.Text))
            {
                string localAe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), stem, "autoexec");
                AutoexecBox.Text = Directory.Exists(aeCandidate) ? aeCandidate : (Directory.Exists(localAe) ? localAe : aeCandidate);
            }
            string scCandidate = Path.Combine(exeDir, "scripts");
            if (string.IsNullOrWhiteSpace(ScriptsBox.Text))
            {
                string localSc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), stem, "scripts");
                ScriptsBox.Text = Directory.Exists(scCandidate) ? scCandidate : (Directory.Exists(localSc) ? localSc : scCandidate);
            }
        }
    }

    private void BrowseAutoexec_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select Autoexec Folder" };
        if (dlg.ShowDialog() == true)
            AutoexecBox.Text = dlg.FolderName;
    }

    private void BrowseScripts_Click(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Select Scripts Folder" };
        if (dlg.ShowDialog() == true)
            ScriptsBox.Text = dlg.FolderName;
    }

    private void Save_Click(object s, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            if (!string.IsNullOrWhiteSpace(ExePathBox.Text))
                name = Path.GetFileNameWithoutExtension(ExePathBox.Text.Trim());
            else
            {
                MessageBox.Show("Please enter an Executor Name.", "Missing Name", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        string exePath = ExePathBox.Text.Trim();
        string procName = ProcessBox.Text.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(procName))
            procName = !string.IsNullOrWhiteSpace(exePath) ? Path.GetFileNameWithoutExtension(exePath) : name;

        string ae = AutoexecBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(ae) && !string.IsNullOrWhiteSpace(exePath))
            ae = Path.Combine(Path.GetDirectoryName(exePath) ?? "", "autoexec");

        string sc = ScriptsBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(sc) && !string.IsNullOrWhiteSpace(ae))
            sc = Path.Combine(Directory.GetParent(ae)?.FullName ?? "", "scripts");

        Result.Name = name;
        Result.ProcessName = procName;
        Result.ExePath = exePath;
        Result.AutoexecPath = ae;
        Result.ScriptsPath = sc;
        Result.WeaoSlug = WeaoSlugCombo.Text.Trim().ToLowerInvariant();

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object s, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
