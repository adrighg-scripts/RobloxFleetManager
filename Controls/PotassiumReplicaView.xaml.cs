using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using RobloxFleetManager.Models;
using RobloxFleetManager.Native;
using RobloxFleetManager.Services;
using RobloxFleetManager.UI;

namespace RobloxFleetManager.Controls;

public sealed class ScriptExplorerItem
{
    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public bool IsAutoexec { get; init; }
}

public sealed class ScriptBloxItem
{
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string ScriptCode { get; init; } = string.Empty;
}

internal sealed class EditorTabState
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public bool IsStartTab { get; init; }
    public string Title { get; set; } = "Untitled";
    public string? FilePath { get; set; }
    public string Content { get; set; } = "print(\"Hello from Potassium Replica!\")\n";
    public bool IsDirty { get; set; }
}

public partial class PotassiumReplicaView : UserControl
{
    private static readonly HttpClient ScriptBloxHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private App? _app;
    private readonly List<ScriptExplorerItem> _allScripts = new();
    private readonly List<ScriptExplorerItem> _allAutoexec = new();
    private readonly List<EditorTabState> _tabs = new();
    private EditorTabState? _activeTab;
    private int _untitledCounter = 1;
    private bool _updatingEditor;
    private bool _isLoadingUi = true;
    private string _activeSubPage = "Start"; // "Start" | "Editor" | "ScriptBlox" | "Settings"

    private string GetActiveExecutorName()
        => ActiveProfile?.Name is { Length: > 0 } n ? n : "Executor";

    private string GetActiveProcessName()
        => ActiveProfile?.EffectiveProcessName ?? string.Empty;

    private string GetActiveRootDir()
    {
        var p = ActiveProfile;
        if (p != null)
        {
            if (!string.IsNullOrWhiteSpace(p.AutoexecPath))
            {
                var parent = Directory.GetParent(p.AutoexecPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (parent != null) return parent.FullName;
            }
            if (!string.IsNullOrWhiteSpace(p.ExePath))
                return Path.GetDirectoryName(p.ExePath) ?? string.Empty;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), GetActiveExecutorName());
    }

    private string GetActiveAutoexecDir()
    {
        var p = ActiveProfile;
        if (p != null && !string.IsNullOrWhiteSpace(p.AutoexecPath)) return p.AutoexecPath;
        if (_app != null && !string.IsNullOrWhiteSpace(_app.ConfigStore.Config.PotassiumAutoexecPath))
            return _app.ConfigStore.Config.PotassiumAutoexecPath;
        return Path.Combine(GetActiveRootDir(), "autoexec");
    }

    private string GetActiveScriptsDir()
    {
        var p = ActiveProfile;
        if (p != null && !string.IsNullOrWhiteSpace(p.ScriptsPath)) return p.ScriptsPath;
        return Path.Combine(GetActiveRootDir(), "scripts");
    }

    private string GetActiveAutoexecOffDir()
        => Path.Combine(GetActiveRootDir(), "autoexec off");

    private ExecutorProfile? ActiveProfile
        => _app != null ? ExecutorDiscoveryService.GetActiveProfile(_app.ConfigStore.Config) : null;

    public event Action<string>? StatusMessage;
    public event Action? ActiveExecutorChanged;

    public PotassiumReplicaView()
    {
        InitializeComponent();
        ScriptBloxHttp.DefaultRequestHeaders.UserAgent.ParseAdd("RobloxFleetStudio/1.0");

        _tabs.Add(new EditorTabState { IsStartTab = true, Title = "Start", Content = "" });
        _tabs.Add(new EditorTabState { Title = "Untitled 1", Content = "print(\"Hello World!\")\n" });
        _activeTab = _tabs[0];

        PreviewKeyDown += OnEditorPreviewKeyDown;
    }

    public void Initialize(App app)
    {
        _app = app;
        PotConsoleList.ItemsSource = _app.InstanceManager.ConsoleLogs;
        PotConsoleList.DisplayMemberPath = nameof(ConsoleLogEntry.DisplayText);

        RefreshExecutorProfilesCombo();
        ApplyActiveExecutorBranding();
        LoadSettingsUi();
        RefreshExplorer();
        RefreshRecentScriptsUi();
        RenderTabs();
        SwitchToTab(_tabs[0]);
        RefreshStatusAndTargets();

        _isLoadingUi = false;

        // Auto-deploy bridge script and auto-start executor when any Executor-Allowed account is running or set to auto-start
        var cfg = _app.ConfigStore.Config;
        if (ActiveProfile != null && cfg.AutoDeployPotassiumBridge)
        {
            try { PotassiumBridgeDeployer.DeployBridgeScript(cfg); } catch { }
        }
        bool willAutoStartAllowed = cfg.Accounts.Any(a => a.Enabled && !a.IsCleanIsolated &&
            (a.AutoStartOnLaunch || cfg.AutoLaunchGroups.Contains(a.GroupName ?? "Default", StringComparer.OrdinalIgnoreCase)));
        bool anyRunningAllowed = _app.InstanceManager.Instances.Any(i => i.Pid > 0 && !i.IsCleanIsolated);
        if (ActiveProfile != null && cfg.AutoStartPotassiumHidden && IsRunningElevated() && (willAutoStartAllowed || anyRunningAllowed))
        {
            _ = EnsurePotassiumRunningAsync(hideWindow: cfg.HidePotassiumWindow);
        }
    }

    private void RefreshExecutorProfilesCombo()
    {
        if (_app == null) return;
        bool wasLoading = _isLoadingUi;
        _isLoadingUi = true;
        var profiles = _app.ConfigStore.Config.ExecutorProfiles;
        ExecutorProfileCombo.ItemsSource = null;
        ExecutorProfileCombo.ItemsSource = profiles;
        var active = ActiveProfile;
        ExecutorProfileCombo.SelectedItem = active;
        _isLoadingUi = wasLoading;
    }

    private void ApplyActiveExecutorBranding()
    {
        var active = ActiveProfile;
        bool hasActive = active != null;
        string name = hasActive ? active!.Name : "Executor";

        NoExecBanner.Visibility = hasActive ? Visibility.Collapsed : Visibility.Visible;
        StartTitleLbl.Text = hasActive ? name : "No Executor Selected";
        StartSettingsSubLbl.Text = hasActive
            ? $"Auto-attach {name} hidden & bridge options."
            : "Add or configure a custom Roblox executor.";
        ExecSettingsTitleLbl.Text = $"{name} Integration Settings";
        ExecExeLabel.Text = $"{name}.exe Path (for hidden background auto-attach without opening {name} manually)";
        HidePotWindowChk.Content = $"Keep background {name} window hidden offscreen";
        AutoStartPotChk.Content = $"Auto-start hidden {name} when Fleet Studio launches";
        ShowExecWinBtn.Content = $"Open {name} Window";
        HideExecWinBtn.Content = $"Hide {name} Window Now";
        RestartAdminHideBtn.Content = $"Restart Manager as Admin (Hide {name})";
        OpenExecFolderBtn.Content = $"Open {name} Folder";
        ConsoleTitleLbl.Text = $"{name.ToUpperInvariant()} CONSOLE";
        EditExecProfileBtn.IsEnabled = hasActive;
        RemoveCustomExecBtn.IsEnabled = hasActive && (active!.IsCustom || (_app?.ConfigStore.Config.ExecutorProfiles.Count ?? 0) > 1);
    }

    private sealed record ExecTargetEntry(string? AccountId, int Pid, string DisplayText, bool IsAllowed = true)
    {
        public override string ToString() => DisplayText;
    }

    public void RefreshStatusAndTargets()
    {
        if (_app == null) return;

        var cfg = _app.ConfigStore.Config;
        if (RevealExecTargetBtn != null)
            RevealExecTargetBtn.Visibility = cfg.HideUsernames ? Visibility.Visible : Visibility.Collapsed;

        int prevPid = (ExecTargetCombo.SelectedItem as ExecTargetEntry)?.Pid ?? 0;
        var items = new List<ExecTargetEntry> { new(null, 0, "All Executor-Allowed Running", IsAllowed: true) };
        foreach (var inst in _app.InstanceManager.Instances.Where(i => i.Pid > 0 && !i.IsCleanIsolated))
            items.Add(new ExecTargetEntry(inst.AccountId, inst.Pid, $"{inst.VisibleAccountName} (PID {inst.Pid})", IsAllowed: true));
        foreach (var inst in _app.InstanceManager.Instances.Where(i => i.Pid > 0 && i.IsCleanIsolated))
            items.Add(new ExecTargetEntry(inst.AccountId, inst.Pid, $"{inst.VisibleAccountName} [CLEAN - No Exec]", IsAllowed: false));

        bool changed = ExecTargetCombo.ItemsSource is not List<ExecTargetEntry> existing ||
                       existing.Count != items.Count ||
                       existing.Zip(items).Any(p => p.First != p.Second);
        if (changed)
        {
            ExecTargetCombo.ItemsSource = items;
            var match = items.FirstOrDefault(x => x.Pid == prevPid && x.IsAllowed);
            ExecTargetCombo.SelectedItem = match ?? items[0];
        }

        var active = ActiveProfile;
        string execName = active?.Name ?? "Executor";
        string procName = GetActiveProcessName();

        int connectedCount = _app.InstanceManager.Instances.Count(i => i.Pid > 0 && i.ExecutorConnected && !i.IsCleanIsolated);
        int runningAllowed = _app.InstanceManager.Instances.Count(i => i.Pid > 0 && !i.IsCleanIsolated);
        int runningClean = _app.InstanceManager.Instances.Count(i => i.Pid > 0 && i.IsCleanIsolated);
        bool execRunning = !string.IsNullOrWhiteSpace(procName) && Process.GetProcessesByName(procName).Length > 0;

        bool canExecuteAny = active != null && runningAllowed > 0 &&
            (ExecTargetCombo.SelectedItem is not ExecTargetEntry selEntry || selEntry.IsAllowed);
        ExecuteTabBtn.IsEnabled = canExecuteAny;
        ExecuteTabBtn.ToolTip = active == null
            ? "No executor configured"
            : (runningAllowed == 0
                ? (runningClean > 0 ? "Disabled: running accounts are CLEAN / NO EXEC" : "Launch an Executor-Allowed account first")
                : "Execute current Luau script (Ctrl+Enter / F5)");

        AttachBtn.IsEnabled = active == null || runningAllowed > 0 || runningClean == 0;
        AttachBtn.ToolTip = (!AttachBtn.IsEnabled)
            ? "Disabled: only CLEAN / NO EXEC accounts are currently running"
            : "Deploy bridge & launch/attach active executor";

        if (active == null)
        {
            AttachedDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "StatusDanger");
            AttachedStatusLbl.Text = "No executor";
            StartSubLbl.Text = "No executor detected — click '+ Add Custom Executor' to configure yours.";
            PotBgStatusLbl.Text = "Executor: Not Configured   ·   ";
            OpenPotassiumBtn.Content = "Add Executor";
            return;
        }

        if (connectedCount > 0)
        {
            AttachedDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "StatusSuccess");
            AttachedStatusLbl.Text = $"{connectedCount} client(s) attached";
            StartSubLbl.Text = $"Bridge Active ({execName}) · {connectedCount} of {runningAllowed} client(s) attached";
        }
        else if (runningAllowed > 0)
        {
            AttachedDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "StatusWarning");
            AttachedStatusLbl.Text = $"Waiting attach ({runningAllowed} running)";
            StartSubLbl.Text = $"{runningAllowed} Roblox client(s) running · Click Attach to inject {execName}";
        }
        else
        {
            AttachedDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "StatusDanger");
            AttachedStatusLbl.Text = "No client";
            StartSubLbl.Text = execRunning
                ? $"{execName} running in background · No Roblox client running yet"
                : "No client attached · Launch an account or click → Attach";
        }

        PotBgStatusLbl.Text = execRunning
            ? (cfg.HidePotassiumWindow ? $"{execName}: Running (Hidden)   ·   " : $"{execName}: Open   ·   ")
            : $"{execName}: Standby   ·   ";

        OpenPotassiumBtn.Content = (!cfg.HidePotassiumWindow && execRunning) ? $"Hide {execName}" : $"Open {execName}";

        if (execRunning && cfg.HidePotassiumWindow)
            HideReadyExecutorWindows(procName);
    }

    private static bool IsRunningElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private void LoadSettingsUi()
    {
        if (_app == null) return;
        var cfg = _app.ConfigStore.Config;
        var active = ActiveProfile;
        bool wasLoading = _isLoadingUi;
        _isLoadingUi = true;
        PotExePathBox.Text = active?.ExePath ?? cfg.PotassiumExePath;
        ExecAutoexecPathBox.Text = active?.AutoexecPath ?? cfg.PotassiumAutoexecPath;
        HidePotWindowChk.IsChecked = cfg.HidePotassiumWindow;
        AutoStartPotChk.IsChecked = cfg.AutoStartPotassiumHidden;
        _isLoadingUi = wasLoading;
    }

    public void RefreshExplorer()
    {
        if (_app == null) return;
        string autoexecDir = GetActiveAutoexecDir();
        string scriptsDir = GetActiveScriptsDir();

        _allScripts.Clear();
        _allAutoexec.Clear();

        if (!string.IsNullOrWhiteSpace(scriptsDir) && Directory.Exists(scriptsDir))
        {
            foreach (string f in Directory.GetFiles(scriptsDir).OrderBy(Path.GetFileName))
            {
                string ext = Path.GetExtension(f);
                if (ext.Equals(".lua", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".luau", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    _allScripts.Add(new ScriptExplorerItem { Name = Path.GetFileName(f), FullPath = f, IsAutoexec = false });
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(autoexecDir) && Directory.Exists(autoexecDir))
        {
            foreach (string f in Directory.GetFiles(autoexecDir).OrderBy(Path.GetFileName))
            {
                string name = Path.GetFileName(f);
                if (name.Equals(PotassiumBridgeDeployer.BridgeFileName, StringComparison.OrdinalIgnoreCase))
                    continue;
                _allAutoexec.Add(new ScriptExplorerItem { Name = name, FullPath = f, IsAutoexec = true });
            }
        }

        ApplyExplorerFilter();
    }

    private void ApplyExplorerFilter()
    {
        string q = FilterScriptsBox.Text?.Trim() ?? string.Empty;
        var sList = string.IsNullOrEmpty(q)
            ? _allScripts
            : _allScripts.Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        var aList = string.IsNullOrEmpty(q)
            ? _allAutoexec
            : _allAutoexec.Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        ScriptsList.ItemsSource = sList;
        AutoExecList.ItemsSource = aList;
        ScriptsCountLbl.Text = $"({sList.Count})";
        AutoExecCountLbl.Text = $"({aList.Count})";
    }

    private void RefreshRecentScriptsUi()
    {
        if (_app == null) return;
        var items = new List<ScriptExplorerItem>();
        foreach (string path in _app.ConfigStore.Config.RecentScripts.ToList())
        {
            if (File.Exists(path))
                items.Add(new ScriptExplorerItem { Name = Path.GetFileName(path), FullPath = path });
        }
        if (items.Count == 0)
        {
            items.AddRange(_allScripts.Take(5));
        }
        RecentScriptsList.ItemsSource = items;
    }

    private void RenderTabs()
    {
        TabStripPanel.Children.Clear();
        foreach (var tab in _tabs)
        {
            bool isSelected = _activeTab == tab;
            var border = new Border
            {
                Margin = new Thickness(2, 4, 2, 0),
                Padding = new Thickness(10, 5, tab.IsStartTab ? 10 : 6, 5),
                CornerRadius = new CornerRadius(5, 5, 0, 0),
                BorderThickness = new Thickness(1, 1, 1, 0),
                Cursor = Cursors.Hand
            };
            border.SetResourceReference(Border.BackgroundProperty, isSelected ? "BgWindow" : "BgCard");
            border.SetResourceReference(Border.BorderBrushProperty, isSelected ? "AccentColor" : "BorderColor");

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var lbl = new TextBlock
            {
                Text = (tab.IsStartTab ? "☆ " : "") + tab.Title + (tab.IsDirty && !tab.IsStartTab ? "*" : ""),
                FontSize = 11.5,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 150,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, isSelected ? "TextPrimary" : "TextSecondary");
            row.Children.Add(lbl);

            if (!tab.IsStartTab)
            {
                var closeBtn = new Button
                {
                    Content = "×",
                    FontSize = 11,
                    Padding = new Thickness(5, 0, 3, 0),
                    Margin = new Thickness(6, 0, 0, 0),
                    Background = System.Windows.Media.Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    Tag = tab
                };
                closeBtn.SetResourceReference(Control.ForegroundProperty, "TextMuted");
                closeBtn.Click += CloseTabBtn_Click;
                row.Children.Add(closeBtn);
            }

            border.Child = row;
            border.MouseLeftButtonUp += (_, _) => SwitchToTab(tab);
            TabStripPanel.Children.Add(border);
        }
    }

    private void SwitchToTab(EditorTabState tab)
    {
        SaveCurrentEditorBuffer();
        _activeTab = tab;

        if (tab.IsStartTab)
        {
            ShowSubPage("Start");
            BottomTabNameLbl.Text = "<> Start";
        }
        else
        {
            _updatingEditor = true;
            CodeEditorBox.Text = tab.Content;
            UpdateLineNumbers();
            _updatingEditor = false;
            ShowSubPage("Editor");
            BottomTabNameLbl.Text = $"<> {tab.Title}";
            CodeEditorBox.Focus();
        }
        RenderTabs();
    }

    private void ShowSubPage(string page)
    {
        _activeSubPage = page;
        StartView.Visibility = page == "Start" ? Visibility.Visible : Visibility.Collapsed;
        EditorView.Visibility = page == "Editor" ? Visibility.Visible : Visibility.Collapsed;
        ScriptBloxView.Visibility = page == "ScriptBlox" ? Visibility.Visible : Visibility.Collapsed;
        PotSettingsView.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveCurrentEditorBuffer()
    {
        if (_activeTab != null && !_activeTab.IsStartTab && _activeSubPage == "Editor")
            _activeTab.Content = CodeEditorBox.Text;
    }

    private void OpenFileInTab(string filePath)
    {
        if (!File.Exists(filePath)) return;

        var existing = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            SwitchToTab(existing);
            return;
        }

        try
        {
            string code = File.ReadAllText(filePath);
            var tab = new EditorTabState
            {
                Title = Path.GetFileName(filePath),
                FilePath = filePath,
                Content = code,
                IsDirty = false
            };
            _tabs.Add(tab);
            RecordRecentScript(filePath);
            SwitchToTab(tab);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke("Could not open file: " + ex.Message);
        }
    }

    private void RecordRecentScript(string filePath)
    {
        if (_app == null) return;
        var list = _app.ConfigStore.Config.RecentScripts;
        list.RemoveAll(p => string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, filePath);
        if (list.Count > 8) list.RemoveRange(8, list.Count - 8);
        _app.ConfigStore.Save();
        RefreshRecentScriptsUi();
    }

    private void UpdateLineNumbers()
    {
        int lines = Math.Max(1, CodeEditorBox.Text.Split('\n').Length);
        LineNumbersLbl.Text = string.Join("\n", Enumerable.Range(1, lines));
    }

    private void CodeEditorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingEditor || _activeTab == null || _activeTab.IsStartTab) return;
        _activeTab.Content = CodeEditorBox.Text;
        if (!_activeTab.IsDirty)
        {
            _activeTab.IsDirty = true;
            RenderTabs();
        }
        UpdateLineNumbers();
    }

    private void NewTab_Click(object sender, RoutedEventArgs e)
    {
        _untitledCounter++;
        var tab = new EditorTabState
        {
            Title = $"Untitled {_untitledCounter}",
            Content = "print(\"Hello World!\")\n"
        };
        _tabs.Add(tab);
        SwitchToTab(tab);
    }

    private void CloseTabBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is EditorTabState tab && !tab.IsStartTab)
        {
            int idx = _tabs.IndexOf(tab);
            _tabs.Remove(tab);
            if (_activeTab == tab)
                SwitchToTab(_tabs[Math.Max(0, idx - 1)]);
            else
                RenderTabs();
        }
    }

    private void ExecTargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ExecTargetCombo.SelectedItem is ExecTargetEntry entry && !entry.IsAllowed)
            ExecTargetCombo.SelectedIndex = 0;
        RefreshStatusAndTargets();
    }

    private void ScriptItemContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (_app == null || sender is not ContextMenu cm) return;
        bool canExec = ActiveProfile != null && _app.InstanceManager.Instances.Any(i => i.Pid > 0 && !i.IsCleanIsolated);
        foreach (var item in cm.Items.OfType<MenuItem>())
        {
            if (item.Tag as string == "exec")
                item.IsEnabled = canExec;
        }
    }

    private void ExecuteTab_Click(object sender, RoutedEventArgs e)
    {
        if (_app == null) return;
        SaveCurrentEditorBuffer();
        string code = (_activeTab != null && !_activeTab.IsStartTab) ? _activeTab.Content : CodeEditorBox.Text;
        ExecuteLuauCode(code);
    }

    private void ExecuteLuauCode(string code)
    {
        if (_app == null || string.IsNullOrWhiteSpace(code)) return;

        if (ExecTargetCombo.SelectedItem is not ExecTargetEntry target || target.Pid <= 0)
        {
            int count = _app.InstanceManager.EnqueueScriptForAllAllowed(code);
            StatusMessage?.Invoke(count > 0
                ? $"Executed script on {count} attached client(s)."
                : "No attached clients ready yet. Launch a client & click Attach.");
            return;
        }

        var inst = _app.InstanceManager.FindByPid(target.Pid);
        if (inst != null)
        {
            _app.InstanceManager.EnqueueScriptForAccount(inst.AccountId, code, out string msg);
            StatusMessage?.Invoke(msg);
        }
    }

    private void RevealExecTarget_Click(object sender, RoutedEventArgs e)
    {
        if (_app == null || !_app.ConfigStore.Config.HideUsernames) return;
        if (ExecTargetCombo.SelectedItem is ExecTargetEntry target && !string.IsNullOrWhiteSpace(target.AccountId))
        {
            _app.InstanceManager.ToggleRevealAccountName(target.AccountId);
            RefreshStatusAndTargets();
        }
        else
        {
            bool anyHidden = _app.InstanceManager.Instances.Any(i => i.HideUsernames && !i.IsNameRevealed);
            foreach (var inst in _app.InstanceManager.Instances)
                inst.IsNameRevealed = anyHidden;
            _app.InstanceManager.NotifyLogDisplaysChanged();
            RefreshStatusAndTargets();
        }
    }

    private void PotConsoleList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_app == null || !_app.ConfigStore.Config.HideUsernames) return;
        if (PotConsoleList.SelectedItem is ConsoleLogEntry entry && !string.IsNullOrWhiteSpace(entry.AccountId))
        {
            _app.InstanceManager.ToggleRevealAccountName(entry.AccountId);
            RefreshStatusAndTargets();
        }
    }

    private void SaveTab_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab == null || _activeTab.IsStartTab) return;
        SaveCurrentEditorBuffer();

        if (string.IsNullOrWhiteSpace(_activeTab.FilePath))
        {
            string scriptsDir = GetActiveScriptsDir();
            Directory.CreateDirectory(scriptsDir);
            var sfd = new SaveFileDialog
            {
                InitialDirectory = scriptsDir,
                FileName = _activeTab.Title.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) ? _activeTab.Title : _activeTab.Title + ".lua",
                Filter = "Luau / Lua Script (*.lua;*.luau)|*.lua;*.luau|All Files (*.*)|*.*"
            };
            if (sfd.ShowDialog() != true) return;
            _activeTab.FilePath = sfd.FileName;
            _activeTab.Title = Path.GetFileName(sfd.FileName);
        }

        try
        {
            File.WriteAllText(_activeTab.FilePath, _activeTab.Content);
            _activeTab.IsDirty = false;
            RecordRecentScript(_activeTab.FilePath);
            RefreshExplorer();
            RenderTabs();
            BottomTabNameLbl.Text = $"<> {_activeTab.Title}";
            StatusMessage?.Invoke($"Saved {_activeTab.Title}");
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke("Save failed: " + ex.Message);
        }
    }

    private void ClearTab_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab != null && !_activeTab.IsStartTab)
        {
            CodeEditorBox.Clear();
            _activeTab.Content = string.Empty;
        }
    }

    public async Task OpenExecutorWindowVisibleAsync()
    {
        if (_app == null || ActiveProfile == null) return;
        string procName = GetActiveProcessName();
        bool execRunning = !string.IsNullOrWhiteSpace(procName) && Process.GetProcessesByName(procName).Length > 0;

        _app.ConfigStore.Config.HidePotassiumWindow = false;
        HidePotWindowChk.IsChecked = false;
        _app.ConfigStore.Save();

        if (execRunning)
            ShowExecutorWindows(procName);
        else
            await EnsurePotassiumRunningAsync(hideWindow: false, allowPromptElevation: false);

        RefreshStatusAndTargets();
    }

    private async void OpenPotassium_Click(object sender, RoutedEventArgs e)
    {
        if (_app == null) return;
        if (ActiveProfile == null)
        {
            AddCustomExecutor_Click(sender, e);
            return;
        }

        string procName = GetActiveProcessName();
        bool execRunning = !string.IsNullOrWhiteSpace(procName) && Process.GetProcessesByName(procName).Length > 0;

        // Clean toggle: if currently visible, hide it back cleanly; otherwise open/restore it
        if (execRunning && !_app.ConfigStore.Config.HidePotassiumWindow)
        {
            _app.ConfigStore.Config.HidePotassiumWindow = true;
            HidePotWindowChk.IsChecked = true;
            _app.ConfigStore.Save();
            HideAllExecutorWindows(procName);
            RefreshStatusAndTargets();
            return;
        }

        _app.ConfigStore.Config.HidePotassiumWindow = false;
        HidePotWindowChk.IsChecked = false;
        _app.ConfigStore.Save();

        if (execRunning)
            ShowExecutorWindows(procName);
        else
            await EnsurePotassiumRunningAsync(hideWindow: false, allowPromptElevation: false);

        RefreshStatusAndTargets();
    }

    private async void Attach_Click(object sender, RoutedEventArgs e)
    {
        if (_app == null) return;
        if (ActiveProfile == null)
        {
            AddCustomExecutor_Click(sender, e);
            return;
        }
        if (_app.ConfigStore.Config.StrictCleanBlockExecutorLaunch &&
            _app.InstanceManager.Instances.Any(i => i.Pid > 0 && i.IsCleanIsolated))
        {
            var ans = MessageBox.Show(
                $"One or more CLEAN / NO EXEC accounts are currently running.\n\n" +
                $"If you start or attach '{GetActiveExecutorName()}' while AutoAttach is enabled, it may inject into those excluded accounts.\n\n" +
                $"Do you want to start '{GetActiveExecutorName()}' anyway?",
                "Strict Clean Guard Warning",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ans != MessageBoxResult.Yes)
                return;
        }
        try
        {
            string bridgePath = PotassiumBridgeDeployer.DeployBridgeScript(_app.ConfigStore.Config);
            StatusMessage?.Invoke($"Bridge deployed ({Path.GetFileName(bridgePath)}). Connecting {GetActiveExecutorName()}...");
            await EnsurePotassiumRunningAsync(hideWindow: _app.ConfigStore.Config.HidePotassiumWindow, allowPromptElevation: true);
            RefreshStatusAndTargets();
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke("Attach error: " + ex.Message);
        }
    }

    public async Task EnsurePotassiumRunningAsync(bool hideWindow, bool allowPromptElevation = false)
    {
        if (_app == null) return;
        var active = ActiveProfile;
        if (active == null)
        {
            StatusMessage?.Invoke("No executor configured. Click '+ Add Custom Executor'.");
            return;
        }

        string execName = active.Name;
        string procName = active.EffectiveProcessName;

        if (!string.IsNullOrWhiteSpace(procName))
        {
            var existing = Process.GetProcessesByName(procName);
            if (existing.Length > 0)
            {
                if (hideWindow) HideReadyExecutorWindows(procName);
                return;
            }
        }

        string? exe = active.ExePath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            ExecutorDiscoveryService.InitializeAndDiscover(_app.ConfigStore.Config);
            exe = ActiveProfile?.ExePath;
        }

        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            StatusMessage?.Invoke($"{execName}.exe not found automatically. Set its path in Executor Settings.");
            return;
        }

        try
        {
            var proc = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                WindowStyle = ProcessWindowStyle.Normal,
                UseShellExecute = true
            });

            if (proc != null && hideWindow && !string.IsNullOrWhiteSpace(procName))
            {
                // Allow executor UI/WebView2 & AutoAttach loop to initialize cleanly before parking offscreen
                await Task.Delay(2600);
                for (int i = 0; i < 120 && !proc.HasExited; i++)
                {
                    foreach (var kp in Process.GetProcessesByName(procName))
                        HideProcessWindowsFromTaskbarAndScreen(kp.Id, moveOffscreen: true);
                    await Task.Delay(50);
                }
            }
        }
        catch (System.ComponentModel.Win32Exception wex) when (wex.NativeErrorCode == 740 || wex.Message.Contains("elevation", StringComparison.OrdinalIgnoreCase))
        {
            if (allowPromptElevation)
            {
                var ans = MessageBox.Show(
                    $"{execName} requires Administrator privileges.\n\n" +
                    "Restart RobloxFleetManager as Administrator now so it can launch & hide the executor automatically?",
                    $"Admin Required for {execName}",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ans == MessageBoxResult.Yes) RestartElevated();
            }
            else
            {
                StatusMessage?.Invoke($"{execName} requires Admin privileges — use 'Restart Manager as Admin' in Settings.");
            }
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke($"Failed to launch {execName}: " + ex.Message);
        }
    }

    private void RestartAsAdmin_Click(object s, RoutedEventArgs e) => RestartElevated();

    private void RestartElevated()
    {
        if (_app == null) return;
        try
        {
            _app.ConfigStore.Config.AutoStartPotassiumHidden = true;
            _app.ConfigStore.Config.HidePotassiumWindow = true;
            _app.ConfigStore.Save();

            string exe = Process.GetCurrentProcess().MainModule?.FileName ?? "";
            if (string.IsNullOrWhiteSpace(exe)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas"
            });
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke("Elevation cancelled or failed: " + ex.Message);
        }
    }

    private static void HideReadyExecutorWindows(string procName)
    {
        if (string.IsNullOrWhiteSpace(procName)) return;
        foreach (var p in Process.GetProcessesByName(procName))
        {
            try { HideProcessWindowsFromTaskbarAndScreen(p.Id, moveOffscreen: true); } catch { }
        }
    }

    private static void HideAllExecutorWindows(string procName)
    {
        if (string.IsNullOrWhiteSpace(procName)) return;
        foreach (var p in Process.GetProcessesByName(procName))
            HideProcessWindowsFromTaskbarAndScreen(p.Id, moveOffscreen: true);
    }

    private static void HideProcessWindowsFromTaskbarAndScreen(int pid, bool moveOffscreen)
    {
        Win32Interop.EnumWindows((hwnd, _) =>
        {
            Win32Interop.GetWindowThreadProcessId(hwnd, out uint wPid);
            if ((int)wPid == pid && Win32Interop.IsWindowVisible(hwnd))
            {
                Win32Interop.GetWindowRect(hwnd, out var r);
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w >= 250 && h >= 180)
                {
                    Win32Interop.RemoveFromTaskbar(hwnd);
                    if (moveOffscreen)
                        Win32Interop.HideWhenAppMinimized(hwnd);
                }
            }
            return true;
        }, 0);
    }

    private static void ShowExecutorWindows(string procName)
    {
        if (string.IsNullOrWhiteSpace(procName)) return;
        foreach (var p in Process.GetProcessesByName(procName))
        {
            Win32Interop.EnumWindows((hwnd, _) =>
            {
                Win32Interop.GetWindowThreadProcessId(hwnd, out uint wPid);
                if ((int)wPid == p.Id && Win32Interop.IsWindowVisible(hwnd))
                {
                    Win32Interop.GetWindowRect(hwnd, out var r);
                    int w = r.Right - r.Left, h = r.Bottom - r.Top;
                    if (w >= 250 && h >= 180)
                        Win32Interop.RestoreAppWindow(hwnd, 140, 90, 1080, 680);
                }
                return true;
            }, 0);
        }
    }

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control && _activeSubPage == "Editor")
        {
            SaveTab_Click(sender, e);
            e.Handled = true;
        }
        else if ((e.Key == Key.F5 || (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)) && _activeSubPage == "Editor")
        {
            ExecuteTab_Click(sender, e);
            e.Handled = true;
        }
    }

    // --- Explorer & Context Actions ---
    private void RefreshExplorer_Click(object s, RoutedEventArgs e)
    {
        if (_app != null)
        {
            ExecutorDiscoveryService.InitializeAndDiscover(_app.ConfigStore.Config);
            _app.ConfigStore.Save();
            RefreshExecutorProfilesCombo();
            ApplyActiveExecutorBranding();
            LoadSettingsUi();
        }
        RefreshExplorer();
    }

    private void RescanExecutors_Click(object s, RoutedEventArgs e)
    {
        if (_app == null) return;
        ExecutorDiscoveryService.InitializeAndDiscover(_app.ConfigStore.Config);
        _app.ConfigStore.Save();
        RefreshExecutorProfilesCombo();
        ApplyActiveExecutorBranding();
        LoadSettingsUi();
        RefreshExplorer();
        RefreshStatusAndTargets();
        ActiveExecutorChanged?.Invoke();
        StatusMessage?.Invoke($"Detected {_app.ConfigStore.Config.ExecutorProfiles.Count} executor profile(s). Active: {GetActiveExecutorName()}.");
    }

    private void SwitchToExecutorProfile(ExecutorProfile chosen)
    {
        if (_app == null) return;
        var cfg = _app.ConfigStore.Config;
        cfg.ActiveExecutorId = chosen.Id;
        ExecutorDiscoveryService.SyncConfigFromActiveProfile(cfg);
        cfg.AutoDeployPotassiumBridge = cfg.AutoDeployPotassiumBridge;
        _app.ConfigStore.Save();

        if (cfg.AutoDeployPotassiumBridge && !string.IsNullOrWhiteSpace(cfg.PotassiumAutoexecPath))
        {
            try { PotassiumBridgeDeployer.DeployBridgeScript(cfg); } catch { }
        }

        RefreshExecutorProfilesCombo();
        ApplyActiveExecutorBranding();
        LoadSettingsUi();
        RefreshExplorer();
        RefreshStatusAndTargets();
        ActiveExecutorChanged?.Invoke();
        StatusMessage?.Invoke($"Active executor switched to {chosen.Name}.");
    }

    private void ExecutorProfileCombo_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi || _app == null) return;
        if (ExecutorProfileCombo.SelectedItem is not ExecutorProfile chosen) return;
        SwitchToExecutorProfile(chosen);
    }

    private void AddCustomExecutor_Click(object s, RoutedEventArgs e)
    {
        if (_app == null) return;
        var dlg = new ExecutorDialog(null) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;

        var cfg = _app.ConfigStore.Config;
        cfg.ExecutorProfiles.Add(dlg.Result);
        SwitchToExecutorProfile(dlg.Result);
    }

    private void EditCurrentExecutor_Click(object s, RoutedEventArgs e)
    {
        if (_app == null) return;
        var active = ActiveProfile;
        if (active == null) { AddCustomExecutor_Click(s, e); return; }

        var dlg = new ExecutorDialog(active) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;

        active.Name = dlg.Result.Name;
        active.ProcessName = dlg.Result.ProcessName;
        active.ExePath = dlg.Result.ExePath;
        active.AutoexecPath = dlg.Result.AutoexecPath;
        active.ScriptsPath = dlg.Result.ScriptsPath;
        active.WeaoSlug = dlg.Result.WeaoSlug;
        SwitchToExecutorProfile(active);
    }

    private void RemoveCurrentExecutor_Click(object s, RoutedEventArgs e)
    {
        if (_app == null) return;
        var active = ActiveProfile;
        if (active == null) return;

        var cfg = _app.ConfigStore.Config;
        if (!active.IsCustom && cfg.ExecutorProfiles.Count <= 1) return;

        if (MessageBox.Show($"Remove executor profile '{active.Name}'?", "Remove Executor", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        cfg.ExecutorProfiles.RemoveAll(p => p.Id == active.Id);
        var next = cfg.ExecutorProfiles.FirstOrDefault();
        cfg.ActiveExecutorId = next?.Id ?? string.Empty;
        ExecutorDiscoveryService.SyncConfigFromActiveProfile(cfg);
        _app.ConfigStore.Save();

        RefreshExecutorProfilesCombo();
        ApplyActiveExecutorBranding();
        LoadSettingsUi();
        RefreshExplorer();
        RefreshStatusAndTargets();
        ActiveExecutorChanged?.Invoke();
    }
    private void CollapseExplorer_Click(object s, RoutedEventArgs e)
    {
        ExplorerCol.Width = new GridLength(0);
        ExpandExplorerBtn.Visibility = Visibility.Visible;
    }
    private void ExpandExplorer_Click(object s, RoutedEventArgs e)
    {
        ExplorerCol.Width = new GridLength(230);
        ExpandExplorerBtn.Visibility = Visibility.Collapsed;
    }
    private void FilterScriptsBox_TextChanged(object s, TextChangedEventArgs e) => ApplyExplorerFilter();

    private void ExplorerFile_Click(object s, RoutedEventArgs e)
    {
        if (s is Button b && b.Tag is ScriptExplorerItem item)
            OpenFileInTab(item.FullPath);
    }

    private void RecentScript_Click(object s, RoutedEventArgs e)
    {
        if (s is Button b && b.Tag is ScriptExplorerItem item)
            OpenFileInTab(item.FullPath);
    }

    private static ScriptExplorerItem? ItemFromMenu(object sender)
    {
        if (sender is MenuItem mi && mi.Parent is ContextMenu cm && cm.PlacementTarget is FrameworkElement fe)
            return fe.Tag as ScriptExplorerItem;
        return null;
    }

    private void MenuOpenFile_Click(object s, RoutedEventArgs e)
    {
        var item = ItemFromMenu(s);
        if (item != null) OpenFileInTab(item.FullPath);
    }

    private void MenuExecuteFile_Click(object s, RoutedEventArgs e)
    {
        var item = ItemFromMenu(s);
        if (item != null && File.Exists(item.FullPath))
            ExecuteLuauCode(File.ReadAllText(item.FullPath));
    }

    private void MenuCopyAutoexec_Click(object s, RoutedEventArgs e)
    {
        var item = ItemFromMenu(s);
        if (item == null || _app == null || !File.Exists(item.FullPath)) return;
        string dir = GetActiveAutoexecDir();
        Directory.CreateDirectory(dir);
        File.Copy(item.FullPath, Path.Combine(dir, item.Name), overwrite: true);
        RefreshExplorer();
        StatusMessage?.Invoke($"Copied {item.Name} to Auto Execute.");
    }

    private void MenuToggleAutoexec_Click(object s, RoutedEventArgs e)
    {
        var item = ItemFromMenu(s);
        if (item == null || !File.Exists(item.FullPath)) return;
        string offDir = GetActiveAutoexecOffDir();
        Directory.CreateDirectory(offDir);
        File.Move(item.FullPath, Path.Combine(offDir, item.Name), overwrite: true);
        RefreshExplorer();
        StatusMessage?.Invoke($"Moved {item.Name} to autoexec off.");
    }

    private void MenuDeleteFile_Click(object s, RoutedEventArgs e)
    {
        var item = ItemFromMenu(s);
        if (item == null || !File.Exists(item.FullPath)) return;
        if (MessageBox.Show($"Delete '{item.Name}' from disk?", "Delete Script", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
        {
            File.Delete(item.FullPath);
            RefreshExplorer();
        }
    }

    // --- ScriptBlox Explorer & Start Cards ---
    private void OpenScriptBlox_Click(object s, RoutedEventArgs e)
    {
        ShowSubPage("ScriptBlox");
        BottomTabNameLbl.Text = "<> Explore scripts";
        if (ScriptBloxResultsList.ItemsSource == null)
            _ = SearchScriptBloxAsync(string.IsNullOrWhiteSpace(ScriptBloxQueryBox.Text) ? "blox fruits" : ScriptBloxQueryBox.Text);
    }

    private void OpenPotSettings_Click(object s, RoutedEventArgs e)
    {
        ShowSubPage("Settings");
        BottomTabNameLbl.Text = "<> Settings";
    }

    private void BackToStart_Click(object s, RoutedEventArgs e) => SwitchToTab(_tabs[0]);

    private void ScriptBloxQueryBox_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _ = SearchScriptBloxAsync(ScriptBloxQueryBox.Text);
    }

    private void SearchScriptBlox_Click(object s, RoutedEventArgs e) => _ = SearchScriptBloxAsync(ScriptBloxQueryBox.Text);

    private async Task SearchScriptBloxAsync(string query)
    {
        ScriptBloxStatusLbl.Text = "Searching ScriptBlox...";
        try
        {
            string url = $"https://scriptblox.com/api/script/search?q={Uri.EscapeDataString(query.Trim())}&max=20";
            string json = await ScriptBloxHttp.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var list = new List<ScriptBloxItem>();
            if (doc.RootElement.TryGetProperty("result", out var res) && res.TryGetProperty("scripts", out var arr))
            {
                foreach (var el in arr.EnumerateArray())
                {
                    string title = el.TryGetProperty("title", out var t) ? (t.GetString() ?? "Untitled") : "Untitled";
                    string game = el.TryGetProperty("game", out var g) && g.TryGetProperty("name", out var gn) ? (gn.GetString() ?? "") : "";
                    string code = el.TryGetProperty("script", out var sc) ? (sc.GetString() ?? "") : "";
                    bool verified = el.TryGetProperty("verified", out var v) && v.ValueKind == JsonValueKind.True;
                    if (string.IsNullOrWhiteSpace(code)) continue;
                    list.Add(new ScriptBloxItem
                    {
                        Title = (verified ? "✔ " : "") + title,
                        Subtitle = string.IsNullOrWhiteSpace(game) ? "Universal / Other" : $"Game: {game}",
                        ScriptCode = code
                    });
                }
            }
            ScriptBloxResultsList.ItemsSource = list;
            ScriptBloxStatusLbl.Text = $"{list.Count} script(s) loaded";
        }
        catch (Exception ex)
        {
            ScriptBloxStatusLbl.Text = "ScriptBlox error: " + ex.Message;
        }
    }

    private void ScriptBloxLoad_Click(object s, RoutedEventArgs e)
    {
        if (s is Button b && b.Tag is ScriptBloxItem item)
        {
            var tab = new EditorTabState
            {
                Title = item.Title.Replace("✔ ", "")[..Math.Min(24, item.Title.Replace("✔ ", "").Length)] + ".lua",
                Content = item.ScriptCode,
                IsDirty = true
            };
            _tabs.Add(tab);
            SwitchToTab(tab);
        }
    }

    private void ScriptBloxRun_Click(object s, RoutedEventArgs e)
    {
        if (s is Button b && b.Tag is ScriptBloxItem item)
            ExecuteLuauCode(item.ScriptCode);
    }

    // --- Settings & Console Drawer ---
    private void BrowsePotExe_Click(object s, RoutedEventArgs e)
    {
        string execName = GetActiveExecutorName();
        var ofd = new OpenFileDialog { Title = $"Select {execName}.exe", Filter = "Executor Executable (*.exe)|*.exe|All Files (*.*)|*.*" };
        if (ofd.ShowDialog() == true && _app != null)
        {
            PotExePathBox.Text = ofd.FileName;
            var active = ActiveProfile;
            if (active != null)
            {
                active.ExePath = ofd.FileName;
                if (string.IsNullOrWhiteSpace(active.ProcessName))
                    active.ProcessName = Path.GetFileNameWithoutExtension(ofd.FileName);
            }
            _app.ConfigStore.Config.PotassiumExePath = ofd.FileName;
            _app.ConfigStore.Save();
            RefreshStatusAndTargets();
        }
    }

    private void BrowseAutoexecFolder_Click(object s, RoutedEventArgs e)
    {
        if (_app == null) return;
        var dlg = new OpenFolderDialog { Title = $"Select {GetActiveExecutorName()} Autoexec Folder" };
        if (dlg.ShowDialog() == true)
        {
            ExecAutoexecPathBox.Text = dlg.FolderName;
            var active = ActiveProfile;
            if (active != null)
                active.AutoexecPath = dlg.FolderName;
            ExecutorDiscoveryService.SyncConfigFromActiveProfile(_app.ConfigStore.Config);
            _app.ConfigStore.Save();
            RefreshExplorer();
            StatusMessage?.Invoke("Autoexec path updated: " + dlg.FolderName);
        }
    }

    private void AutoDetectPotExe_Click(object s, RoutedEventArgs e)
    {
        if (_app == null) return;
        ExecutorDiscoveryService.InitializeAndDiscover(_app.ConfigStore.Config);
        _app.ConfigStore.Save();
        RefreshExecutorProfilesCombo();
        ApplyActiveExecutorBranding();
        LoadSettingsUi();
        RefreshExplorer();
        RefreshStatusAndTargets();
        ActiveExecutorChanged?.Invoke();

        string? hit = ActiveProfile?.ExePath;
        StatusMessage?.Invoke(!string.IsNullOrWhiteSpace(hit)
            ? $"Detected {GetActiveExecutorName()}: {hit}"
            : $"Could not auto-detect {GetActiveExecutorName()}.exe — browse manually or '+ Add Custom'.");
    }

    private void PotSettingText_LostFocus(object s, RoutedEventArgs e)
    {
        if (_isLoadingUi || _app == null) return;
        var active = ActiveProfile;
        string exeTxt = PotExePathBox.Text.Trim();
        string aeTxt = ExecAutoexecPathBox.Text.Trim();
        if (active != null)
        {
            active.ExePath = exeTxt;
            active.AutoexecPath = aeTxt;
            ExecutorDiscoveryService.SyncConfigFromActiveProfile(_app.ConfigStore.Config);
        }
        else
        {
            _app.ConfigStore.Config.PotassiumExePath = exeTxt;
            _app.ConfigStore.Config.PotassiumAutoexecPath = aeTxt;
        }
        _app.ConfigStore.Save();
        RefreshExplorer();
    }

    private void PotSettingChk_Changed(object s, RoutedEventArgs e)
    {
        if (_isLoadingUi || _app == null) return;
        _app.ConfigStore.Config.HidePotassiumWindow = HidePotWindowChk.IsChecked == true;
        _app.ConfigStore.Config.AutoStartPotassiumHidden = AutoStartPotChk.IsChecked == true;
        _app.ConfigStore.Save();
    }

    private void ShowPotWindow_Click(object s, RoutedEventArgs e)
    {
        if (_app != null)
        {
            HidePotWindowChk.IsChecked = false;
            _app.ConfigStore.Config.HidePotassiumWindow = false;
            _app.ConfigStore.Save();
        }
        ShowExecutorWindows(GetActiveProcessName());
    }

    private void HidePotWindow_Click(object s, RoutedEventArgs e)
    {
        if (_app != null)
        {
            HidePotWindowChk.IsChecked = true;
            _app.ConfigStore.Config.HidePotassiumWindow = true;
            _app.ConfigStore.Save();
        }
        HideAllExecutorWindows(GetActiveProcessName());
    }

    private void DeployBridgeLocal_Click(object s, RoutedEventArgs e)
    {
        if (_app == null) return;
        try
        {
            string path = PotassiumBridgeDeployer.DeployBridgeScript(_app.ConfigStore.Config);
            StatusMessage?.Invoke("Bridge deployed to " + path);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke("Bridge deploy failed: " + ex.Message);
        }
    }

    private void OpenPotFolder_Click(object s, RoutedEventArgs e)
    {
        string dir = GetActiveRootDir();
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private void ToggleConsole_Click(object s, RoutedEventArgs e)
    {
        bool open = ConsoleDrawer.Visibility != Visibility.Visible;
        ConsoleDrawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ToggleConsoleBtn.Content = open ? "Console ▴" : "Console ▾";
    }

    private void ClearConsole_Click(object s, RoutedEventArgs e) => _app?.InstanceManager.ConsoleLogs.Clear();
}
