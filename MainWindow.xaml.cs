using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using RobloxFleetManager.Controls;
using RobloxFleetManager.Models;
using RobloxFleetManager.Services;
using RobloxFleetManager.UI;

namespace RobloxFleetManager;

public partial class MainWindow : Window
{
    private readonly App _app;
    private readonly Dictionary<string, (Border Card, EmbeddedRobloxHost Host)> _tileHosts = new();
    private bool _isInitializingUi = true;
    private bool _isSyncingRightPanel;
    private bool _rightPanelEditedByUser;
    private bool _isClosingPromptOpen;
    private readonly HashSet<string> _activeReLoginPrompts = new();
    private string? _expiredBannerAccountId;
    private bool _executorBannerDismissed;
    private nint _lastFocusedHwnd;
    private double _lastMiniViewportWidth;
    private Point _dragSelectStart;
    private bool _dragSelectArmed;
    private bool _isMarqueeSelecting;
    private DataGridRow? _toggleDeselectCandidateRow;
    private DataGrid? _activeDragGrid;
    private Canvas? _activeDragOverlay;
    private Border? _activeDragMarquee;

    public MainWindow(App app)
    {
        InitializeComponent();
        _app = app;
        _app.InstanceManager.BackgroundSourceBoundsProvider = GetBackgroundSourceScreenBounds;

        InstancesGrid.ItemsSource = _app.InstanceManager.Instances;
        AttachMarqueeSelection(InstancesGrid, SelectionOverlay, SelectionMarquee);
        InstancesGrid.SelectionChanged += (_, _) => SyncRightPanelFromSelection();
        TelemetryGrid.ItemsSource = _app.InstanceManager.Instances;
        AttachMarqueeSelection(TelemetryGrid, TelemetrySelectionOverlay, TelemetrySelectionMarquee);
        TelemetryGrid.SelectionChanged += (_, _) => SyncSelectionActionStates();
        VersionsGrid.ItemsSource = _app.WeaoService.KnownVersions;
        WatchdogLogList.ItemsSource = _app.InstanceManager.WatchdogEvents;

        LoadSettingsIntoUi();
        RefreshGroupChoices();
        SyncRightPanelFromSelection();
        BuildThemeCards();
        RebuildMiniGridTiles();
        PotassiumView.Initialize(_app);
        PotassiumView.StatusMessage += msg => Dispatcher.BeginInvoke(() => FooterStatusLbl.Text = msg);
        PotassiumView.ActiveExecutorChanged += () => Dispatcher.BeginInvoke(OnActiveExecutorChanged);
        SyncExecutorNavLabel();

        _app.WeaoService.StatusRefreshed += () => Dispatcher.BeginInvoke(RefreshWeaoBanner);
        _app.WatchdogService.InternetStatusChanged += online => Dispatcher.BeginInvoke(() => RefreshInternetBadge(online));
        _app.InstanceManager.WindowCaptured += inst => Dispatcher.BeginInvoke(() => OnWindowCaptured(inst));
        _app.InstanceManager.FocusChanged += id => Dispatcher.BeginInvoke(() => OnFocusChanged(id));
        _app.InstanceManager.TelemetryUpdated += () => Dispatcher.BeginInvoke(RefreshTelemetryUi);
        _app.InstanceManager.ExecutorAttachNeeded += () => Dispatcher.BeginInvoke(() =>
            _ = PotassiumView.EnsurePotassiumRunningAsync(_app.ConfigStore.Config.HidePotassiumWindow));
        _app.InstanceManager.AccountReLoginRequired += (inst, reason) => Dispatcher.BeginInvoke(() => HandleAccountReLoginRequired(inst, reason));
        _app.ThemeManager.ThemeChanged += t => Dispatcher.BeginInvoke(() => OnThemeChanged(t));

        Loaded += (_, _) =>
        {
            UpdateMiniGridTileSizes();
            SyncAllViewportVisuals();
            AlignFocusedWindow();
        };
        LocationChanged += (_, _) => OnHostWindowBoundsChanged();
        SizeChanged += (_, _) => OnHostWindowBoundsChanged();
        StateChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            UpdateMiniGridTileSizes();
            OnHostWindowBoundsChanged();
            SyncAllViewportVisuals();
            AlignFocusedWindow();
        });
        FocusRobloxHost.SizeChanged += (_, _) => AlignFocusedWindow();
        MiniGridScroll.SizeChanged += (_, _) =>
        {
            UpdateMiniGridTileSizes();
            SyncAllViewportVisuals();
        };
        MiniGridScroll.ScrollChanged += (_, _) =>
        {
            if (Math.Abs(MiniGridScroll.ViewportWidth - _lastMiniViewportWidth) > 1.0)
                UpdateMiniGridTileSizes();
            SyncAllViewportVisuals();
        };
        Closing += (_, args) =>
        {
            if (_isClosingPromptOpen)
            {
                args.Cancel = true;
                return;
            }
            _isClosingPromptOpen = true;
            try
            {
                // Park any enlarged window offscreen BEFORE showing confirmation so nothing covers it!
                if (_lastFocusedHwnd != 0 && Native.Win32Interop.IsWindow(_lastFocusedHwnd))
                    _app.InstanceManager.ParkBehindApp(_lastFocusedHwnd);
                if (!string.IsNullOrEmpty(_app.InstanceManager.FocusedAccountId))
                    _app.InstanceManager.FocusInstance(null);

                var activeExec = ExecutorDiscoveryService.GetActiveProfile(_app.ConfigStore.Config);
                string execProc = activeExec?.EffectiveProcessName ?? string.Empty;
                string execTitle = activeExec?.Name ?? "Executor";
                int active = _app.InstanceManager.RunningCount;
                int potCount = !string.IsNullOrWhiteSpace(execProc) ? Process.GetProcessesByName(execProc).Length : 0;
                var choice = ShowCloseManagerConfirmDialog(active, potCount, execTitle);
                if (choice == MessageBoxResult.Cancel)
                {
                    args.Cancel = true;
                    return;
                }
                if (choice == MessageBoxResult.Yes)
                {
                    _app.InstanceManager.ClearActiveSessionSnapshot();
                    foreach (var inst in _app.InstanceManager.Instances.Where(i => i.Pid > 0).ToList())
                        _app.InstanceManager.KillInstance(inst.AccountId, clearDesired: true, reason: "App closed");
                    foreach (var rb in Process.GetProcessesByName("RobloxPlayerBeta"))
                    {
                        try { if (!rb.HasExited) rb.Kill(entireProcessTree: true); } catch { }
                    }
                    if (!string.IsNullOrWhiteSpace(execProc))
                    {
                        foreach (var pot in Process.GetProcessesByName(execProc))
                        {
                            try { if (!pot.HasExited) pot.Kill(entireProcessTree: true); } catch { }
                        }
                    }
                }
                else
                {
                    _app.InstanceManager.KeepInstancesOpenOnExit();
                }
            }
            finally
            {
                _isClosingPromptOpen = false;
            }
        };
        Closed += (_, _) =>
        {
            foreach (var pair in _tileHosts.Values)
                pair.Host.UnregisterThumb();
            FocusRobloxHost.UnregisterThumb();
        };

        _isInitializingUi = false;

        RefreshWeaoBanner();
        RefreshInternetBadge(_app.WatchdogService.IsInternetOnline);
        RefreshTelemetryUi();

        // Launch AutoStart accounts if configured
        _ = AutoStartEnabledAccountsAsync();
    }

    private async Task AutoStartEnabledAccountsAsync()
    {
        var cfg = _app.ConfigStore.Config;
        var prevSessionIds = _app.InstanceManager.PreviousSessionDesiredAccountIds;
        foreach (var acc in cfg.Accounts.Where(a => a.Enabled &&
            (a.AutoStartOnLaunch ||
             cfg.AutoLaunchGroups.Contains(a.GroupName ?? "Default", StringComparer.OrdinalIgnoreCase) ||
             (a.AutoRestart && prevSessionIds.Contains(a.Id))))
            .OrderBy(a => a.IsCleanIsolated)
            .ToList())
        {
            var inst = _app.InstanceManager.FindByAccountId(acc.Id);
            if (inst != null && inst.Pid > 0)
            {
                long expectedPlace = acc.TargetPlaceId > 0 ? acc.TargetPlaceId : cfg.DefaultPlaceId;
                bool asExpected = inst.IsInGameReported &&
                                  string.IsNullOrEmpty(inst.LastErrorCode) &&
                                  (expectedPlace <= 0 || inst.PlaceId == expectedPlace);

                if (cfg.SkipAutoStartIfAlreadyValid && asExpected)
                {
                    _app.InstanceManager.AddWatchdogLog(
                        $"Skipped Auto-Start for {inst.VisibleAccountName}: already running on Place {inst.PlaceId} (PID {inst.Pid}).",
                        inst.AccountId);
                    continue;
                }

                if (!asExpected)
                {
                    await _app.InstanceManager.RestartInstanceAsync(acc.Id, "Adopted window not in expected place/state");
                    continue;
                }
            }

            await _app.InstanceManager.LaunchAccountAsync(acc.Id);
        }
    }

    private void LoadSettingsIntoUi()
    {
        var cfg = _app.ConfigStore.Config;
        JoinPlaceIdBox.Text = cfg.DefaultPlaceId > 0 ? cfg.DefaultPlaceId.ToString() : "";
        JoinJobIdBox.Text = cfg.LastJoinJobId;
        FollowUsernameBox.Text = cfg.LastFollowUsername;
        HideUsernamesChk.IsChecked = cfg.HideUsernames;
        HideUsernamesSettingsChk.IsChecked = cfg.HideUsernames;
        StrictCleanGuardChk.IsChecked = cfg.StrictCleanBlockExecutorLaunch;
        AutoReLoginChk.IsChecked = cfg.AutoReLoginExpiredAccounts;
        AdoptExistingChk.IsChecked = cfg.AdoptExistingRobloxOnStartup;
        SkipAutoStartValidChk.IsChecked = cfg.SkipAutoStartIfAlreadyValid;
        RefreshSavedPlacePresets();
        _ = UpdatePlaceTitleAsync(cfg.DefaultPlaceId);
        WatchdogEnabledChk.IsChecked = cfg.WatchdogEnabled;
        NetDetectChk.IsChecked = cfg.DetectInternetOutage;
        HomeTimeoutBox.Text = cfg.HomeStuckGraceSeconds.ToString();
        SoftGraceBox.Text = cfg.SoftReconnectGraceSeconds.ToString();

        EcoQosChk.IsChecked = cfg.EnableEcoQoS;
        LowPrioChk.IsChecked = cfg.LowerBackgroundPriority;
        TrimMemChk.IsChecked = cfg.AutoTrimMemory;
        Disable3dChk.IsChecked = cfg.Disable3dRenderingInBackground;
        MuteAudioChk.IsChecked = cfg.MuteBackgroundAudio;
        BgFpsBox.Text = cfg.BackgroundFpsCap.ToString();
        FocusFpsBox.Text = cfg.FocusFpsCap.ToString();
        StaggerBox.Text = cfg.StaggerLaunchSeconds.ToString();

        ApiEndpointLbl.Text = _app.BridgeServer.IsListening
            ? $"HTTP API Active: http://127.0.0.1:{cfg.ApiPort}/"
            : $"API Error: {_app.BridgeServer.LastError}";

        string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? "RobloxFleetManager.exe";
        var mcpObj = new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["roblox-fleet-manager"] = new
                {
                    command = exePath,
                    args = new[] { "--mcp", cfg.ApiPort.ToString() }
                }
            }
        };
        McpSnippetBox.Text = JsonSerializer.Serialize(mcpObj, new JsonSerializerOptions { WriteIndented = true });
        ThemeTagText.Text = _app.ThemeManager.CurrentTheme.Name;
    }

    private void AttachMarqueeSelection(DataGrid grid, Canvas overlay, Border marquee)
    {
        grid.PreviewMouseLeftButtonDown += (s, e) => Grid_PreviewMouseLeftButtonDown(grid, overlay, marquee, e);
        grid.PreviewMouseMove += (s, e) => Grid_PreviewMouseMove(grid, overlay, marquee, e);
        grid.PreviewMouseLeftButtonUp += (s, e) => Grid_PreviewMouseLeftButtonUp(grid, marquee, e);
        grid.LostMouseCapture += (_, _) => EndMarqueeSelection();
    }

    private void Grid_PreviewMouseLeftButtonDown(DataGrid grid, Canvas overlay, Border marquee, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject dep) return;

        // Ignore clicks on action buttons, scrollbars, or column headers
        DependencyObject? walker = dep;
        DataGridRow? hitRow = null;
        while (walker != null && walker != grid)
        {
            if (walker is System.Windows.Controls.Primitives.ButtonBase ||
                walker is System.Windows.Controls.Primitives.ScrollBar ||
                walker is System.Windows.Controls.Primitives.DataGridColumnHeader)
            {
                _dragSelectArmed = false;
                _toggleDeselectCandidateRow = null;
                return;
            }
            if (walker is DataGridRow r) hitRow = r;
            walker = VisualTreeHelper.GetParent(walker);
        }

        _activeDragGrid = grid;
        _activeDragOverlay = overlay;
        _activeDragMarquee = marquee;
        _dragSelectStart = e.GetPosition(grid);
        _dragSelectArmed = true;
        _isMarqueeSelecting = false;
        _toggleDeselectCandidateRow = (System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None
            && hitRow != null && hitRow.IsSelected && grid.SelectedItems.Count == 1)
            ? hitRow
            : null;
    }

    private void Grid_PreviewMouseMove(DataGrid grid, Canvas overlay, Border marquee, System.Windows.Input.MouseEventArgs e)
    {
        if (!_dragSelectArmed || _activeDragGrid != grid || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed)
            return;

        Point cur = e.GetPosition(grid);
        if (!_isMarqueeSelecting)
        {
            if (Math.Abs(cur.X - _dragSelectStart.X) < 6 && Math.Abs(cur.Y - _dragSelectStart.Y) < 6)
                return;
            _isMarqueeSelecting = true;
            _toggleDeselectCandidateRow = null;
            grid.CaptureMouse();
        }

        double x = Math.Max(0, Math.Min(_dragSelectStart.X, cur.X));
        double y = Math.Max(0, Math.Min(_dragSelectStart.Y, cur.Y));
        double x2 = Math.Min(overlay.ActualWidth, Math.Max(_dragSelectStart.X, cur.X));
        double y2 = Math.Min(overlay.ActualHeight, Math.Max(_dragSelectStart.Y, cur.Y));

        Canvas.SetLeft(marquee, x);
        Canvas.SetTop(marquee, y);
        marquee.Width = Math.Max(1, x2 - x);
        marquee.Height = Math.Max(1, y2 - y);
        marquee.Visibility = Visibility.Visible;

        bool keepExisting = System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control);
        foreach (var item in grid.Items)
        {
            if (grid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row)
                continue;
            try
            {
                Point topLeft = row.TranslatePoint(new Point(0, 0), grid);
                double rTop = topLeft.Y;
                double rBot = rTop + row.ActualHeight;
                bool overlaps = rBot >= y && rTop <= y2;
                if (overlaps) row.IsSelected = true;
                else if (!keepExisting) row.IsSelected = false;
            }
            catch { }
        }
        e.Handled = true;
    }

    private void Grid_PreviewMouseLeftButtonUp(DataGrid grid, Border marquee, System.Windows.Input.MouseButtonEventArgs e)
    {
        bool wasMarquee = _isMarqueeSelecting;
        EndMarqueeSelection();

        if (wasMarquee)
        {
            e.Handled = true;
            return;
        }

        if (_toggleDeselectCandidateRow != null && _activeDragGrid == grid && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None)
        {
            _toggleDeselectCandidateRow.IsSelected = false;
            grid.SelectedItem = null;
            _toggleDeselectCandidateRow = null;
            e.Handled = true;
        }
    }

    private void EndMarqueeSelection()
    {
        _dragSelectArmed = false;
        _isMarqueeSelecting = false;
        if (_activeDragMarquee != null)
            _activeDragMarquee.Visibility = Visibility.Collapsed;
        if (SelectionMarquee != null)
            SelectionMarquee.Visibility = Visibility.Collapsed;
        if (TelemetrySelectionMarquee != null)
            TelemetrySelectionMarquee.Visibility = Visibility.Collapsed;
        if (_activeDragGrid != null && _activeDragGrid.IsMouseCaptured)
            _activeDragGrid.ReleaseMouseCapture();
    }

    private void RefreshWeaoBanner()
    {
        var cur = _app.WeaoService.CurrentVersion;
        var exp = _app.WeaoService.ExecutorStatus;
        var cfg = _app.ConfigStore.Config;

        string activeVer = string.IsNullOrWhiteSpace(cfg.GlobalRobloxVersion)
            ? (cur?.VersionHash ?? "Unknown")
            : cfg.GlobalRobloxVersion;
        SideVersionLbl.Text = $"Global: {activeVer}";

        WeaoLiveLbl.Text = cur != null
            ? $"Roblox Live: {cur.VersionHash} ({cur.ClientVersion})"
            : "Roblox Live: Offline/Unavailable";

        if (exp != null)
        {
            PotassiumStatusLbl.Text = $"{exp.Title}: {exp.StatusSummary} | Req: {exp.RequiredRobloxVersion}";
            PotassiumStatusLbl.Foreground = (Brush)Application.Current.Resources[exp.IsOnline ? "StatusSuccess" : "StatusWarning"];

            bool needsMatch = !string.IsNullOrWhiteSpace(exp.RequiredRobloxVersion) &&
                              !activeVer.Equals(exp.RequiredRobloxVersion, StringComparison.OrdinalIgnoreCase);
            MatchPotassiumBtn.Visibility = needsMatch ? Visibility.Visible : Visibility.Collapsed;

            WeaoDetailLbl.Text = $"Live: {cur?.VersionHash ?? "?"} | Past: {_app.WeaoService.PastVersion?.VersionHash ?? "?"} | {exp.Title}: {(exp.IsOnline ? "ONLINE" : "UPDATING")} (Targets {exp.RequiredRobloxVersion})";
        }
        else
        {
            string execName = ExecutorDiscoveryService.GetActiveProfile(cfg)?.Name ?? "Executor";
            PotassiumStatusLbl.Text = $"{execName} WEAO: Unavailable";
            MatchPotassiumBtn.Visibility = Visibility.Collapsed;
        }

        VersionsGrid.ItemsSource = null;
        VersionsGrid.ItemsSource = _app.WeaoService.KnownVersions;
    }

    private void RefreshInternetBadge(bool online)
    {
        NetStatusBadge.Text = online ? "NET: ONLINE" : "NET: OFFLINE";
        NetStatusBadge.Foreground = (Brush)Application.Current.Resources[online ? "StatusSuccess" : "StatusDanger"];
    }

    private void RefreshTelemetryUi()
    {
        int running = _app.InstanceManager.RunningCount;
        int total = _app.InstanceManager.Instances.Count;
        SideRunningLbl.Text = $"Running: {running} / {total}";
        SideRunningLbl.Foreground = (Brush)Application.Current.Resources[running > 0 ? "StatusSuccess" : "TextMuted"];
        SideRamLbl.Text = $"Total RAM: {_app.InstanceManager.TotalRamMb:F0} MB";
        SideCpuLbl.Text = $"Total CPU: {_app.InstanceManager.TotalCpuPercent:F1}%";
        PotassiumView.RefreshStatusAndTargets();

        var runningIds = _app.InstanceManager.Instances
            .Where(i => i.Pid > 0)
            .Select(i => i.AccountId)
            .ToHashSet();

        if (!runningIds.SetEquals(_tileHosts.Keys))
        {
            if (_app.InstanceManager.FocusedAccountId != null && !runningIds.Contains(_app.InstanceManager.FocusedAccountId))
                _app.InstanceManager.FocusInstance(null);
            RebuildMiniGridTiles();
        }
        else if (NoInstancesViewportBanner != null)
        {
            NoInstancesViewportBanner.Visibility =
                (runningIds.Count == 0 && FocusViewportPanel.Visibility != Visibility.Visible)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }
        UpdateFocusBannerText();
        UpdateExecutorWaitingBanner();
        SyncSelectionActionStates();
    }

    private void UpdateExecutorWaitingBanner()
    {
        var activeExec = ExecutorDiscoveryService.GetActiveProfile(_app.ConfigStore.Config);
        if (activeExec == null)
        {
            ExecutorAlertBanner.Visibility = Visibility.Collapsed;
            return;
        }

        DateTime now = DateTime.UtcNow;
        int waitingCount = _app.InstanceManager.Instances.Count(i =>
            i.Pid > 0 && !i.IsCleanIsolated && !i.ExecutorConnected &&
            i.IsInGameReported && i.StartedAtUtc.HasValue && (now - i.StartedAtUtc.Value).TotalSeconds >= 25);

        if (waitingCount == 0)
        {
            _executorBannerDismissed = false;
            ExecutorAlertBanner.Visibility = Visibility.Collapsed;
            return;
        }

        if (!_executorBannerDismissed)
        {
            ExecutorAlertLbl.Text = $"⚠ {activeExec.Name} is not connected to {waitingCount} running game(s) ('Waiting Bridge') — check executor window (login / update / attach).";
            ExecutorAlertBanner.Visibility = Visibility.Visible;
        }
    }

    private async void OpenExecutorFromBanner_Click(object s, RoutedEventArgs e)
    {
        await PotassiumView.OpenExecutorWindowVisibleAsync();
    }

    private void DismissExecutorBanner_Click(object s, RoutedEventArgs e)
    {
        _executorBannerDismissed = true;
        ExecutorAlertBanner.Visibility = Visibility.Collapsed;
    }

    private void RefreshExecTargetChoices() => PotassiumView.RefreshStatusAndTargets();

    private void RebuildMiniGridTiles()
    {
        foreach (var pair in _tileHosts.Values)
            pair.Host.UnregisterThumb();
        _tileHosts.Clear();
        GridTilesWrap.Children.Clear();

        int tileW = Math.Clamp(_app.ConfigStore.Config.GridTileWidth, 160, 640);
        int tileH = Math.Clamp(_app.ConfigStore.Config.GridTileHeight, 110, 480);

        // ONLY show tiles for instances that are actually running right now (never stopped accounts!)
        var runningInstances = _app.InstanceManager.Instances.Where(i => i.Pid > 0).ToList();
        if (NoInstancesViewportBanner != null)
        {
            NoInstancesViewportBanner.Visibility =
                (runningInstances.Count == 0 && FocusViewportPanel.Visibility != Visibility.Visible)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        foreach (var inst in runningInstances)
        {
            var card = new Border
            {
                Width = tileW,
                Height = tileH,
                DataContext = inst,
                Style = (Style)FindResource("MiniTileBorderStyle")
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Mini-Tile Header (Status dot, Account, Clean badge, Normal/Embed, Enlarge)
            var hdr = new DockPanel { Margin = new Thickness(7, 2, 6, 2) };
            var statusDot = new System.Windows.Shapes.Ellipse
            {
                DataContext = inst,
                Style = (Style)FindResource("StatusDotStyle"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            DockPanel.SetDock(statusDot, Dock.Left);

            var title = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Cursor = _app.ConfigStore.Config.HideUsernames ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow,
                ToolTip = _app.ConfigStore.Config.HideUsernames ? "Click to reveal / hide account name" : null
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            title.SetBinding(TextBlock.TextProperty, new Binding(nameof(InstanceState.VisibleAccountName)) { Source = inst });
            title.MouseLeftButtonUp += (_, args) =>
            {
                if (_app.ConfigStore.Config.HideUsernames)
                {
                    ToggleRevealForInstance(inst);
                    args.Handled = true;
                }
            };

            var normalBtn = new Button
            {
                DataContext = inst,
                Style = (Style)FindResource("NormalToggleBtnStyle"),
                Padding = new Thickness(6, 2, 6, 2),
                FontSize = 9.5,
                Margin = new Thickness(0, 0, 4, 0),
                Tag = inst.AccountId,
                ToolTip = "Use this window normally on desktop (or Embed back)"
            };
            normalBtn.SetBinding(Button.ContentProperty, new Binding(nameof(InstanceState.NormalButtonText)) { Source = inst });
            normalBtn.Click += (s, _) =>
            {
                if (s is Button b && b.Tag is string accId)
                {
                    var cur = _app.InstanceManager.FindByAccountId(accId);
                    if (cur != null)
                    {
                        _app.InstanceManager.SetInstanceNormalWindow(accId, !cur.IsNormalWindow);
                        FooterStatusLbl.Text = cur.IsNormalWindow
                            ? $"'{cur.VisibleAccountName}' detached as Normal standalone window."
                            : $"'{cur.VisibleAccountName}' embedded back into Fleet.";
                    }
                }
            };
            DockPanel.SetDock(normalBtn, Dock.Right);

            var focusBtn = new Button
            {
                Content = "Enlarge",
                Style = (Style)Application.Current.Resources["SmallActionBtn"],
                Padding = new Thickness(6, 2, 6, 2),
                FontSize = 10,
                Tag = inst.AccountId
            };
            focusBtn.Click += (s, _) =>
            {
                if (s is Button b && b.Tag is string accId)
                    _app.InstanceManager.FocusInstance(accId);
            };
            DockPanel.SetDock(focusBtn, Dock.Right);

            var cleanTag = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(4, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = inst.IsCleanIsolated ? Visibility.Visible : Visibility.Collapsed
            };
            cleanTag.SetResourceReference(Border.BackgroundProperty, "CleanBadgeBg");
            var cleanTxt = new TextBlock
            {
                Text = "CLEAN",
                FontSize = 9,
                FontWeight = FontWeights.Bold
            };
            cleanTxt.SetResourceReference(TextBlock.ForegroundProperty, "CleanBadgeFg");
            cleanTag.Child = cleanTxt;
            DockPanel.SetDock(cleanTag, Dock.Right);

            hdr.Children.Add(focusBtn);
            hdr.Children.Add(normalBtn);
            hdr.Children.Add(cleanTag);
            hdr.Children.Add(statusDot);
            hdr.Children.Add(title);
            Grid.SetRow(hdr, 0);
            grid.Children.Add(hdr);

            // Hardware DWM Scaled Full-View Preview Host (no SetParent / zero crash)
            var host = new EmbeddedRobloxHost
            {
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Click to enlarge interactive viewport"
            };
            host.SetClipContainer(MiniGridScroll);
            string capturedId = inst.AccountId;
            host.MouseLeftButtonUp += (_, _) => _app.InstanceManager.FocusInstance(capturedId);
            Grid.SetRow(host, 1);
            grid.Children.Add(host);

            card.Child = grid;
            GridTilesWrap.Children.Add(card);
            _tileHosts[inst.AccountId] = (card, host);
        }

        UpdateMiniGridTileSizes();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            UpdateMiniGridTileSizes();
            SyncAllViewportVisuals();
        });
    }

    private void UpdateMiniGridTileSizes()
    {
        if (MiniGridScroll == null || _tileHosts.Count == 0) return;

        double vpW = MiniGridScroll.ViewportWidth;
        if (vpW <= 40)
            vpW = MiniGridScroll.ActualWidth > 40 ? MiniGridScroll.ActualWidth - 18 : Math.Max(780, ActualWidth - 250);

        _lastMiniViewportWidth = vpW;
        double availW = Math.Max(420, vpW - 4);
        const double marginTotal = 8.0; // Margin = Thickness(4) -> 4px left + 4px right
        double preferredSlot = Math.Clamp(_app.ConfigStore.Config.GridTileWidth, 160, 640) + marginTotal;
        int cols = Math.Max(3, (int)Math.Floor(availW / preferredSlot));

        double cardW = Math.Floor((availW / cols) - marginTotal);
        if (cardW < 130) cardW = 130;
        double cardH = Math.Round(cardW * (9.0 / 16.0) + 30);

        foreach (var pair in _tileHosts.Values)
        {
            pair.Card.Width = cardW;
            pair.Card.Height = cardH;
        }
    }

    private (int x, int y, int w, int h) GetBackgroundSourceScreenBounds()
    {
        int cfgW = Math.Clamp(_app.ConfigStore.Config.SourceRenderWidth, 640, 1920);
        int cfgH = Math.Clamp(_app.ConfigStore.Config.SourceRenderHeight, 360, 1080);
        // Keep all non-enlarged source windows completely off every monitor at (-16000, -16000):
        // never visible on desktop, never behind MainWindow, never poking out on drag/resize/minimize.
        return (-16000, -16000, cfgW, cfgH);
    }

    private bool IsHwndNormalWindow(nint hwnd)
        => hwnd != 0 && _app.InstanceManager.Instances.Any(i => i.Hwnd == hwnd && i.IsNormalWindow);

    private void OnHostWindowBoundsChanged()
    {
        if (_isInitializingUi || !IsLoaded) return;
        if (WindowState == WindowState.Minimized)
        {
            foreach (var inst in _app.InstanceManager.Instances)
            {
                if (inst.Hwnd != 0 && !inst.IsNormalWindow)
                    Native.Win32Interop.HideWhenAppMinimized(inst.Hwnd);
            }
        }
        SyncAllViewportVisuals();
        AlignFocusedWindow();
    }

    private void SyncAllViewportVisuals()
    {
        if (_isInitializingUi || !IsLoaded) return;
        bool onViewportsPage = NavViewportsBtn.IsChecked == true;
        bool gridVisible = onViewportsPage
            && GridToggleCheck.IsChecked == true
            && FocusViewportPanel.Visibility != Visibility.Visible
            && WindowState != WindowState.Minimized;

        string? focusedId = _app.InstanceManager.FocusedAccountId;
        foreach (var inst in _app.InstanceManager.Instances)
        {
            if (!_tileHosts.TryGetValue(inst.AccountId, out var pair)) continue;

            bool suppress = !gridVisible || focusedId == inst.AccountId;
            pair.Host.SetSuppressed(suppress);
            if (inst.Hwnd != 0 && Native.Win32Interop.IsWindow(inst.Hwnd))
            {
                if (pair.Host.AttachedChildHwnd != inst.Hwnd)
                    pair.Host.AttachRobloxWindow(inst.Hwnd);
                else
                    pair.Host.UpdateThumbnailRect();
            }
            else
            {
                pair.Host.UnregisterThumb();
            }
        }
    }

    private void AlignFocusedWindow(bool activateRoblox = false)
    {
        if (_isInitializingUi || !IsLoaded || _isClosingPromptOpen) return;
        string? focusedId = _app.InstanceManager.FocusedAccountId;
        var target = string.IsNullOrWhiteSpace(focusedId) ? null : _app.InstanceManager.FindByAccountId(focusedId);

        bool canShowEnlarged = NavViewportsBtn.IsChecked == true
            && FocusViewportPanel.Visibility == Visibility.Visible
            && WindowState != WindowState.Minimized
            && OwnedWindows.Count == 0
            && target != null
            && !target.IsNormalWindow
            && target.Hwnd != 0
            && Native.Win32Interop.IsWindow(target.Hwnd)
            && FocusRobloxHost.ActualWidth >= 40
            && FocusRobloxHost.ActualHeight >= 40;

        if (!canShowEnlarged)
        {
            if (_lastFocusedHwnd != 0 && Native.Win32Interop.IsWindow(_lastFocusedHwnd) && !IsHwndNormalWindow(_lastFocusedHwnd))
                _app.InstanceManager.ParkBehindApp(_lastFocusedHwnd);
            if (target != null && target.Hwnd != 0 && target.Hwnd != _lastFocusedHwnd && !target.IsNormalWindow)
                _app.InstanceManager.ParkBehindApp(target.Hwnd);
            FocusRobloxHost.UnregisterThumb();
            return;
        }

        FocusRobloxHost.SetSuppressed(false);
        if (FocusRobloxHost.AttachedChildHwnd != target!.Hwnd)
            FocusRobloxHost.AttachRobloxWindow(target.Hwnd);
        else
            FocusRobloxHost.UpdateThumbnailRect();

        Point topLeft = FocusRobloxHost.PointToScreen(new Point(0, 0));
        Point bottomRight = FocusRobloxHost.PointToScreen(new Point(FocusRobloxHost.ActualWidth, FocusRobloxHost.ActualHeight));
        int x = (int)Math.Round(topLeft.X);
        int y = (int)Math.Round(topLeft.Y);
        int w = Math.Max(400, (int)Math.Round(bottomRight.X - topLeft.X));
        int h = Math.Max(260, (int)Math.Round(bottomRight.Y - topLeft.Y));

        _lastFocusedHwnd = target.Hwnd;
        Native.Win32Interop.PositionAsFocusedWindow(target.Hwnd, x, y, w, h, activate: activateRoblox);
    }

    private void SyncExecutorNavLabel()
    {
        var active = ExecutorDiscoveryService.GetActiveProfile(_app.ConfigStore.Config);
        string name = active?.Name ?? "Executor";
        NavExecutorBtn.Content = $"{name} & Console";
        FooterRightLbl.Text = $"WEAO + rdd.weao.gg + {name} IPC";
    }

    private async void OnActiveExecutorChanged()
    {
        SyncExecutorNavLabel();
        foreach (var inst in _app.InstanceManager.Instances)
            inst.RefreshModeBadges();
        await _app.WeaoService.RefreshAsync(_app.ConfigStore.Config.SelectedExploitSlug);
        RefreshWeaoBanner();
    }

    private MessageBoxResult ShowCloseManagerConfirmDialog(int activeCount, int executorCount, string executorName)
    {
        var result = MessageBoxResult.Cancel;
        var dlg = new Window
        {
            Title = "Close Roblox Fleet Studio",
            Width = 440,
            Height = 200,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Topmost = true,
            Background = (Brush)Application.Current.Resources["BgWindow"],
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        };

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var infoStack = new StackPanel();
        infoStack.Children.Add(new TextBlock
        {
            Text = "Close All Running Instances?",
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)Application.Current.Resources["AccentColor"],
            Margin = new Thickness(0, 0, 0, 8)
        });
        infoStack.Children.Add(new TextBlock
        {
            Text = activeCount > 0 || executorCount > 0
                ? $"Currently running: {activeCount} Roblox instance(s){(executorCount > 0 ? $" + {executorCount} {executorName}" : "")}.\nDo you want to close all instances before exiting?"
                : "Do you want to close all Roblox instances before exiting RobloxFleetManager?",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextSecondary"]
        });
        Grid.SetRow(infoStack, 0);
        root.Children.Add(infoStack);

        var btnBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button { Content = "Cancel", Style = (Style)Application.Current.Resources["SecondaryBtn"], Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        cancelBtn.Click += (_, _) => { result = MessageBoxResult.Cancel; dlg.Close(); };

        var noBtn = new Button { Content = "No (Keep Open)", Style = (Style)Application.Current.Resources["SecondaryBtn"], Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        noBtn.Click += (_, _) => { result = MessageBoxResult.No; dlg.Close(); };

        var yesBtn = new Button { Content = "Yes (Close All)", Style = (Style)Application.Current.Resources["PrimaryBtn"], Padding = new Thickness(14, 6, 14, 6) };
        yesBtn.Click += (_, _) => { result = MessageBoxResult.Yes; dlg.Close(); };

        btnBar.Children.Add(cancelBtn);
        btnBar.Children.Add(noBtn);
        btnBar.Children.Add(yesBtn);
        Grid.SetRow(btnBar, 1);
        root.Children.Add(btnBar);

        dlg.Content = root;
        dlg.ShowDialog();
        return result;
    }

    private void OnWindowCaptured(InstanceState inst)
    {
        if (!_tileHosts.ContainsKey(inst.AccountId))
            RebuildMiniGridTiles();

        if (_app.InstanceManager.FocusedAccountId != inst.AccountId && !inst.IsNormalWindow)
            _app.InstanceManager.ParkBehindApp(inst.Hwnd);

        SyncAllViewportVisuals();
        AlignFocusedWindow();
    }

    private void OnFocusChanged(string? focusedAccountId)
    {
        if (string.IsNullOrWhiteSpace(focusedAccountId))
        {
            if (_lastFocusedHwnd != 0 && Native.Win32Interop.IsWindow(_lastFocusedHwnd) && !IsHwndNormalWindow(_lastFocusedHwnd))
                _app.InstanceManager.ParkBehindApp(_lastFocusedHwnd);
            _lastFocusedHwnd = 0;

            FocusRobloxHost.UnregisterThumb();
            FocusViewportPanel.Visibility = Visibility.Collapsed;
            MiniGridScroll.Visibility = Visibility.Visible;
            if (NoInstancesViewportBanner != null)
                NoInstancesViewportBanner.Visibility = _tileHosts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, SyncAllViewportVisuals);
            return;
        }

        var target = _app.InstanceManager.FindByAccountId(focusedAccountId);
        if (target == null) return;

        if (_lastFocusedHwnd != 0 && _lastFocusedHwnd != target.Hwnd && Native.Win32Interop.IsWindow(_lastFocusedHwnd) && !IsHwndNormalWindow(_lastFocusedHwnd))
            _app.InstanceManager.ParkBehindApp(_lastFocusedHwnd);

        NavViewportsBtn.IsChecked = true;
        MiniGridScroll.Visibility = Visibility.Collapsed;
        if (NoInstancesViewportBanner != null)
            NoInstancesViewportBanner.Visibility = Visibility.Collapsed;
        FocusViewportPanel.Visibility = Visibility.Visible;
        UpdateFocusBannerText(target);
        FocusStatsLbl.Text = target.IsCleanIsolated
            ? " · CLEAN MODE (No Executor) · Interactive"
            : $" · Interactive Full-View · {_app.ConfigStore.Config.FocusFpsCap} FPS Cap";

        _lastFocusedHwnd = target.Hwnd;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
        {
            SyncAllViewportVisuals();
            AlignFocusedWindow(activateRoblox: true);
        });
    }

    private void BuildThemeCards()
    {
        ThemesWrapPanel.Children.Clear();
        foreach (var theme in _app.ThemeManager.AllThemes)
        {
            bool isCurrent = theme.Name.Equals(_app.ThemeManager.CurrentTheme.Name, StringComparison.OrdinalIgnoreCase);

            var card = new Button
            {
                Width = 175,
                Height = 82,
                Margin = new Thickness(5),
                Tag = theme.Name,
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var content = new Border
            {
                Background = BrushFromHex(theme.CardBg),
                BorderBrush = BrushFromHex(isCurrent ? theme.Accent : theme.Border),
                BorderThickness = new Thickness(isCurrent ? 2 : 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10)
            };

            var stack = new StackPanel();
            var title = new TextBlock
            {
                Text = theme.Name,
                Foreground = BrushFromHex(theme.TextPrimary),
                FontWeight = FontWeights.Bold,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var cat = new TextBlock
            {
                Text = theme.Category,
                Foreground = BrushFromHex(theme.TextMuted),
                FontSize = 10,
                Margin = new Thickness(0, 2, 0, 8)
            };
            var swatches = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (string hex in new[] { theme.WindowBg, theme.SidebarBg, theme.Accent, theme.Success, theme.Danger })
            {
                swatches.Children.Add(new Border
                {
                    Width = 16, Height = 10, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 4, 0),
                    Background = BrushFromHex(hex)
                });
            }

            stack.Children.Add(title);
            stack.Children.Add(cat);
            stack.Children.Add(swatches);
            content.Child = stack;

            card.Template = CreateCleanButtonTemplate();
            card.Content = content;
            card.Click += (s, _) =>
            {
                if (s is Button b && b.Tag is string tName)
                    _app.ThemeManager.ApplyTheme(tName);
            };
            ThemesWrapPanel.Children.Add(card);
        }
    }

    private static ControlTemplate CreateCleanButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        template.VisualTree = cp;
        return template;
    }

    private static Brush BrushFromHex(string hex)
    {
        try { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        catch { return Brushes.Gray; }
    }

    private void OnThemeChanged(ThemeDefinition t)
    {
        ThemeTagText.Text = t.Name;
        BuildThemeCards();
    }

    // --- Navigation & Chrome ---
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        PageFleet.Visibility = NavFleetBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageViewports.Visibility = NavViewportsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageTelemetry.Visibility = NavTelemetryBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageVersions.Visibility = NavVersionsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageExecutor.Visibility = NavExecutorBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageWatchdog.Visibility = NavWatchdogBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageThemes.Visibility = NavThemesBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            UpdateMiniGridTileSizes();
            SyncAllViewportVisuals();
            AlignFocusedWindow();
        });
    }

    private void OpenViewportsPage_Click(object s, RoutedEventArgs e) => NavViewportsBtn.IsChecked = true;

    private void RefreshGrid_Click(object s, RoutedEventArgs e) => RebuildMiniGridTiles();

    private void StopSelectedFleet_Click(object s, RoutedEventArgs e)
    {
        foreach (var inst in GetSelectedFleetInstances())
            _app.InstanceManager.KillInstance(inst.AccountId, clearDesired: true, reason: "Stopped");
    }

    private void EditFleetAccount_Click(object s, RoutedEventArgs e)
    {
        var first = GetSelectedFleetInstances().FirstOrDefault();
        if (first == null) return;
        var selected = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == first.AccountId);
        if (selected == null) return;
        var dlg = new AccountDialog(selected, _app.AuthService, _app.WeaoService) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            int idx = _app.ConfigStore.Config.Accounts.FindIndex(a => a.Id == selected.Id);
            if (idx >= 0) _app.ConfigStore.Config.Accounts[idx] = dlg.Result;
            _app.ConfigStore.Save();
            RefreshAccountsViews();
        }
    }

    private void MinimizeWindow_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeWindow_Click(object s, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow_Click(object s, RoutedEventArgs e) => Close();

    // --- Fleet & Row Actions ---
    private void StartAll_Click(object s, RoutedEventArgs e)
    {
        _ = Task.Run(async () =>
        {
            foreach (var acc in _app.ConfigStore.Config.Accounts.Where(a => a.Enabled).OrderBy(a => a.IsCleanIsolated).ToList())
                await _app.InstanceManager.LaunchAccountAsync(acc.Id);
        });
    }

    private void StopAll_Click(object s, RoutedEventArgs e)
    {
        foreach (var inst in _app.InstanceManager.Instances.ToList())
            _app.InstanceManager.KillInstance(inst.AccountId, clearDesired: true, reason: "Stopped all");
    }

    private void TrimAllRam_Click(object s, RoutedEventArgs e)
    {
        foreach (var inst in _app.InstanceManager.Instances.Where(i => i.Pid > 0).ToList())
            Native.Win32Interop.TrimProcessMemory(inst.Pid);
        FooterStatusLbl.Text = "Memory trimmed across all running instances.";
    }

    private void RowStart_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is InstanceState inst)
            _ = _app.InstanceManager.LaunchAccountAsync(inst.AccountId);
    }

    private void RowFocus_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is InstanceState inst)
            _app.InstanceManager.FocusInstance(inst.AccountId);
    }

    private void RowRestart_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is InstanceState inst)
            _ = _app.InstanceManager.RestartInstanceAsync(inst.AccountId, "Manual restart");
    }

    private void RowStop_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is InstanceState inst)
            _app.InstanceManager.KillInstance(inst.AccountId, clearDesired: true, reason: "Manual stop");
    }

    private void RowToggleAlwaysNormal_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is InstanceState inst)
        {
            var acc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
            if (acc == null) return;
            acc.AlwaysNormalMode = !acc.AlwaysNormalMode;
            inst.AlwaysNormalMode = acc.AlwaysNormalMode;
            _app.ConfigStore.Save();
            FooterStatusLbl.Text = acc.AlwaysNormalMode
                ? $"'{inst.VisibleAccountName}' will always launch as a Normal standalone window."
                : $"'{inst.VisibleAccountName}' account launch mode set to Managed.";
        }
    }

    private void RowToggleNormalWindow_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is InstanceState inst)
        {
            if (inst.Pid <= 0)
            {
                RowToggleAlwaysNormal_Click(s, e);
                return;
            }
            bool makeNormal = !inst.IsNormalWindow;
            _app.InstanceManager.SetInstanceNormalWindow(inst.AccountId, makeNormal);
            FooterStatusLbl.Text = makeNormal
                ? $"'{inst.VisibleAccountName}' switched to Normal standalone window (use freely on desktop)."
                : $"'{inst.VisibleAccountName}' embedded back into Fleet managed viewports.";
        }
    }

    private void FocusPopOutNormal_Click(object s, RoutedEventArgs e)
    {
        string? fid = _app.InstanceManager.FocusedAccountId;
        if (string.IsNullOrWhiteSpace(fid)) return;
        _app.InstanceManager.SetInstanceNormalWindow(fid, true);
        FooterStatusLbl.Text = $"Detached '{_app.InstanceManager.GetDisplayAccountName(fid)}' as Normal standalone desktop window.";
    }

    private void CtxUseNormalWindow_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedFleetInstances().Where(i => i.Pid > 0).ToList();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more running windows first.";
            return;
        }
        int idx = 0;
        foreach (var inst in targets)
            _app.InstanceManager.SetInstanceNormalWindow(inst.AccountId, true, idx++);
        FooterStatusLbl.Text = $"Switched {targets.Count} running window(s) to Normal standalone mode.";
    }

    private void CtxEmbedWindow_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedFleetInstances().Where(i => i.Pid > 0).ToList();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more running windows first.";
            return;
        }
        foreach (var inst in targets)
            _app.InstanceManager.SetInstanceNormalWindow(inst.AccountId, false);
        FooterStatusLbl.Text = $"Embedded {targets.Count} running window(s) back into Fleet.";
    }

    private void CtxToggleAutoRestart_Click(object s, RoutedEventArgs e)
        => ToggleAutoRestartForTargets(GetSelectedFleetInstances());

    private void RowToggleAutoRestart_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is InstanceState inst)
            ToggleAutoRestartForTargets(new List<InstanceState> { inst });
    }

    private void ToggleAutoRestartTelemetry_Click(object s, RoutedEventArgs e)
        => ToggleAutoRestartForTargets(GetSelectedTelemetryInstances());

    private void ToggleAutoRestartForTargets(List<InstanceState> targets)
    {
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more accounts first to toggle Watchdog Auto-Restart.";
            return;
        }
        bool enable = !targets[0].AutoRestart;
        foreach (var inst in targets)
        {
            var acc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
            if (acc != null) acc.AutoRestart = enable;
            inst.AutoRestart = enable;
            if (!enable) inst.DesiredRunning = false;
            else if (inst.Pid > 0 && !inst.IsNormalWindow) inst.DesiredRunning = true;
        }
        _app.ConfigStore.Save();
        FooterStatusLbl.Text = enable
            ? $"{targets.Count} account(s) set to Watchdog Auto-Restart ON."
            : $"{targets.Count} account(s) set to No Auto-Restart (Watchdog will never restart them).";
    }

    private void StartSelectedTelemetry_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedTelemetryInstances();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more rows in Telemetry first (Drag, Ctrl, or Shift).";
            return;
        }
        FooterStatusLbl.Text = $"Starting {targets.Count} selected account(s)...";
        _ = Task.Run(async () =>
        {
            foreach (var inst in targets.OrderBy(t => t.IsCleanIsolated))
                await _app.InstanceManager.LaunchAccountAsync(inst.AccountId);
        });
    }

    private void CtxToggleAlwaysNormal_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedFleetInstances();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more accounts first to toggle Start Normally (not embedded).";
            return;
        }
        bool enable = !targets[0].AlwaysNormalMode;
        foreach (var inst in targets)
        {
            var acc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
            if (acc != null) acc.AlwaysNormalMode = enable;
            inst.AlwaysNormalMode = enable;
        }
        _app.ConfigStore.Save();
        FooterStatusLbl.Text = enable
            ? $"{targets.Count} account(s) set to Start Normally (not embedded on launch)."
            : $"{targets.Count} account(s) set to Embedded launch.";
    }

    private void RowToggleExecutor_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is InstanceState inst)
        {
            var acc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
            if (acc == null) return;
            acc.ExecutorMode = acc.ExecutorMode == ExecutorAccessMode.AllowExecutor
                ? ExecutorAccessMode.CleanNeverTouch
                : ExecutorAccessMode.AllowExecutor;
            inst.ExecutorMode = acc.ExecutorMode;
            _app.ConfigStore.Save();
            PotassiumView.RefreshStatusAndTargets();
            FooterStatusLbl.Text = acc.IsCleanIsolated
                ? $"'{_app.InstanceManager.GetDisplayAccountName(acc.Id)}' set to CLEAN (Never touch executor)."
                : $"'{_app.InstanceManager.GetDisplayAccountName(acc.Id)}' set to Executor Allowed.";
        }
    }

    private void ToggleExecutorSelected_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedFleetInstances();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more accounts first to toggle Executor access.";
            return;
        }
        bool setClean = !targets[0].IsCleanIsolated;
        foreach (var inst in targets)
        {
            var acc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
            if (acc != null)
            {
                acc.ExecutorMode = setClean ? ExecutorAccessMode.CleanNeverTouch : ExecutorAccessMode.AllowExecutor;
                inst.ExecutorMode = acc.ExecutorMode;
            }
        }
        _app.ConfigStore.Save();
        PotassiumView.RefreshStatusAndTargets();
        FooterStatusLbl.Text = setClean
            ? $"Set {targets.Count} account(s) to CLEAN (No Executor contact)."
            : $"Set {targets.Count} account(s) to Executor Allowed.";
    }

    private void RefreshGroupChoices()
    {
        if (GroupFilterCombo == null) return;
        string? prev = GroupFilterCombo.SelectedItem?.ToString();
        var groups = new List<string> { "All Groups" };
        foreach (var g in _app.ConfigStore.Config.Accounts
                     .Select(a => string.IsNullOrWhiteSpace(a.GroupName) ? "Default" : a.GroupName.Trim())
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(x => x))
        {
            groups.Add(g);
        }
        if (!groups.Contains("Default", StringComparer.OrdinalIgnoreCase))
            groups.Insert(1, "Default");

        _isInitializingUi = true;
        GroupFilterCombo.ItemsSource = groups;
        GroupFilterCombo.SelectedItem = (prev != null && groups.Contains(prev)) ? prev : "All Groups";
        _isInitializingUi = false;

        SyncAutoStartGroupCheckbox();
        ApplyGroupFilter();
    }

    private void SyncAutoStartGroupCheckbox()
    {
        if (GroupFilterCombo == null) return;
        string sel = GroupFilterCombo.SelectedItem?.ToString() ?? "All Groups";
        bool isSpecific = sel != "All Groups";
        _isInitializingUi = true;
        if (AutoStartGroupChk != null)
        {
            AutoStartGroupChk.IsEnabled = isSpecific;
            AutoStartGroupChk.IsChecked = isSpecific &&
                _app.ConfigStore.Config.AutoLaunchGroups.Contains(sel, StringComparer.OrdinalIgnoreCase);
        }
        if (NormalModeGroupChk != null)
        {
            NormalModeGroupChk.IsEnabled = isSpecific;
            NormalModeGroupChk.IsChecked = isSpecific &&
                _app.ConfigStore.Config.NormalModeGroups.Contains(sel, StringComparer.OrdinalIgnoreCase);
        }
        _isInitializingUi = false;
    }

    private void ApplyGroupFilter()
    {
        var view = CollectionViewSource.GetDefaultView(InstancesGrid.ItemsSource);
        if (view == null) return;
        string sel = GroupFilterCombo?.SelectedItem?.ToString() ?? "All Groups";
        if (sel == "All Groups")
        {
            view.Filter = null;
        }
        else
        {
            view.Filter = obj => obj is InstanceState inst &&
                (string.IsNullOrWhiteSpace(inst.GroupName) ? "Default" : inst.GroupName.Trim())
                .Equals(sel, StringComparison.OrdinalIgnoreCase);
        }
        view.Refresh();
    }

    private void GroupFilterCombo_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (_isInitializingUi) return;
        SyncAutoStartGroupCheckbox();
        ApplyGroupFilter();
        SyncRightPanelFromSelection();
    }

    private void AutoStartGroupChk_Changed(object s, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        string sel = GroupFilterCombo.SelectedItem?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(sel) || sel == "All Groups") return;

        var list = _app.ConfigStore.Config.AutoLaunchGroups;
        list.RemoveAll(g => g.Equals(sel, StringComparison.OrdinalIgnoreCase));
        if (AutoStartGroupChk.IsChecked == true)
            list.Add(sel);
        _app.ConfigStore.Save();
        FooterStatusLbl.Text = AutoStartGroupChk.IsChecked == true
            ? $"Group '{sel}' will auto-launch when Fleet Studio starts."
            : $"Group '{sel}' auto-launch disabled.";
    }

    private void NormalModeGroupChk_Changed(object s, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        string sel = GroupFilterCombo.SelectedItem?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(sel) || sel == "All Groups") return;

        var list = _app.ConfigStore.Config.NormalModeGroups;
        list.RemoveAll(g => g.Equals(sel, StringComparison.OrdinalIgnoreCase));
        if (NormalModeGroupChk.IsChecked == true)
            list.Add(sel);
        _app.ConfigStore.Save();
        _app.InstanceManager.SyncAccountsToInstances();
        FooterStatusLbl.Text = NormalModeGroupChk.IsChecked == true
            ? $"Group '{sel}' will always launch in Normal standalone window mode."
            : $"Group '{sel}' Normal Mode launch disabled.";
    }

    private void ToggleGroupNormal_Click(object s, RoutedEventArgs e)
    {
        string sel = GroupFilterCombo.SelectedItem?.ToString() ?? "All Groups";
        var runningInGroup = _app.InstanceManager.Instances
            .Where(i => i.Pid > 0 && (sel == "All Groups" ||
                (string.IsNullOrWhiteSpace(i.GroupName) ? "Default" : i.GroupName.Trim()).Equals(sel, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (runningInGroup.Count == 0)
        {
            FooterStatusLbl.Text = $"No running windows in '{sel}'. Check 'Always Launch Group Normally' to launch them normally.";
            return;
        }

        bool makeNormal = runningInGroup.Any(i => !i.IsNormalWindow);
        int idx = 0;
        foreach (var inst in runningInGroup)
            _app.InstanceManager.SetInstanceNormalWindow(inst.AccountId, makeNormal, idx++);

        FooterStatusLbl.Text = makeNormal
            ? $"Switched {runningInGroup.Count} window(s) in '{sel}' to Normal standalone desktop mode."
            : $"Embedded {runningInGroup.Count} window(s) in '{sel}' back into Fleet.";
    }

    private void LaunchGroup_Click(object s, RoutedEventArgs e)
    {
        string sel = GroupFilterCombo.SelectedItem?.ToString() ?? "All Groups";
        var accs = _app.ConfigStore.Config.Accounts.Where(a => a.Enabled &&
            (sel == "All Groups" || (string.IsNullOrWhiteSpace(a.GroupName) ? "Default" : a.GroupName.Trim()).Equals(sel, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(a => a.IsCleanIsolated)
            .ToList();
        if (accs.Count == 0)
        {
            FooterStatusLbl.Text = $"No enabled accounts in '{sel}'.";
            return;
        }
        FooterStatusLbl.Text = $"Launching {accs.Count} account(s) from '{sel}'...";
        _ = Task.Run(async () =>
        {
            foreach (var acc in accs)
                await _app.InstanceManager.LaunchAccountAsync(acc.Id);
        });
    }

    private void SetGroupSelected_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedFleetInstances();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more accounts first (click or drag across rows).";
            return;
        }

        string? chosen = PromptGroupNameDialog(targets[0].GroupName);
        if (string.IsNullOrWhiteSpace(chosen)) return;
        string clean = chosen.Trim();

        foreach (var inst in targets)
        {
            var acc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
            if (acc != null) acc.GroupName = clean;
            inst.GroupName = clean;
        }
        _app.ConfigStore.Save();
        RefreshGroupChoices();
        GroupFilterCombo.SelectedItem = clean;
        FooterStatusLbl.Text = $"Moved {targets.Count} account(s) to group '{clean}'.";
    }

    private string? PromptGroupNameDialog(string current)
    {
        string? res = null;
        var dlg = new Window
        {
            Title = "Assign Account Group",
            Width = 360,
            Height = 165,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Background = (Brush)Application.Current.Resources["BgWindow"],
            Foreground = (Brush)Application.Current.Resources["TextPrimary"]
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Enter group name (e.g. Farm, Snipe, Alt):", FontSize = 12, Foreground = (Brush)Application.Current.Resources["TextSecondary"], Margin = new Thickness(0, 0, 0, 8) });
        var box = new TextBox { Style = (Style)Application.Current.Resources["FieldBox"], Text = string.IsNullOrWhiteSpace(current) ? "Default" : current, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(box);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", Style = (Style)Application.Current.Resources["SecondaryBtn"], Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => dlg.Close();
        var ok = new Button { Content = "Save Group", Style = (Style)Application.Current.Resources["PrimaryBtn"], Padding = new Thickness(12, 5, 12, 5) };
        ok.Click += (_, _) => { res = box.Text; dlg.Close(); };
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        panel.Children.Add(btns);
        dlg.Content = panel;
        box.Focus();
        box.SelectAll();
        dlg.ShowDialog();
        return res;
    }

    private void OpenGamesBrowser_Click(object s, RoutedEventArgs e)
    {
        _ = long.TryParse(JoinPlaceIdBox.Text.Trim(), out long curPlaceId);
        var win = new GamesBrowserWindow(_app.ConfigStore, curPlaceId, initialTab: 0) { Owner = this };
        win.PlaceSelected += (placeId, jobId, launchNow) =>
        {
            _isSyncingRightPanel = true;
            JoinPlaceIdBox.Text = placeId.ToString();
            JoinJobIdBox.Text = jobId ?? "";
            _isSyncingRightPanel = false;
            _rightPanelEditedByUser = true;

            ApplyRightPanelPlaceToScope(placeId, jobId ?? "", updatePlace: true, updateJob: true);
            RefreshSavedPlacePresets();
            _ = UpdatePlaceTitleAsync(placeId);

            if (launchNow)
            {
                win.Close();
                JoinServer_Click(this, new RoutedEventArgs());
            }
            else
            {
                string scopeDesc = GetScopeSummaryText();
                FooterStatusLbl.Text = string.IsNullOrEmpty(jobId)
                    ? $"Set Place {placeId} ({scopeDesc})."
                    : $"Set Place {placeId} & Job {jobId} ({scopeDesc}).";
            }
        };
        win.ShowDialog();
        RefreshSavedPlacePresets();
    }

    private void Unfocus_Click(object s, RoutedEventArgs e) => _app.InstanceManager.FocusInstance(null);

    private void GridToggle_Changed(object s, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        SyncAllViewportVisuals();
    }

    private List<InstanceState> GetSelectedFleetInstances()
    {
        var list = InstancesGrid.SelectedItems.OfType<InstanceState>().ToList();
        if (list.Count == 0 && InstancesGrid.SelectedItem is InstanceState single)
            list.Add(single);
        return list;
    }

    private List<InstanceState> GetSelectedTelemetryInstances()
    {
        var list = TelemetryGrid.SelectedItems.OfType<InstanceState>().ToList();
        if (list.Count == 0 && TelemetryGrid.SelectedItem is InstanceState single)
            list.Add(single);
        return list;
    }

    private void RestartSelectedTelemetry_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedTelemetryInstances();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more rows in Telemetry first (Drag, Ctrl, or Shift).";
            return;
        }
        FooterStatusLbl.Text = $"Restarting {targets.Count} selected instance(s)...";
        _ = Task.Run(() => Task.WhenAll(targets.Select(inst =>
            _app.InstanceManager.RestartInstanceAsync(inst.AccountId, "Bulk Telemetry restart"))));
    }

    private void StopSelectedTelemetry_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedTelemetryInstances();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more rows in Telemetry first (Drag, Ctrl, or Shift).";
            return;
        }
        foreach (var inst in targets)
            _app.InstanceManager.KillInstance(inst.AccountId, clearDesired: true, reason: "Bulk Telemetry stop");
        FooterStatusLbl.Text = $"Stopped {targets.Count} selected instance(s).";
    }

    private void CtxTelemetryNormalWindow_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedTelemetryInstances().Where(i => i.Pid > 0).ToList();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more running rows in Telemetry first.";
            return;
        }
        int idx = 0;
        foreach (var inst in targets)
            _app.InstanceManager.SetInstanceNormalWindow(inst.AccountId, true, idx++);
        FooterStatusLbl.Text = $"Switched {targets.Count} window(s) to Normal standalone mode.";
    }

    private void CtxTelemetryEmbedWindow_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedTelemetryInstances().Where(i => i.Pid > 0).ToList();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "Select one or more running rows in Telemetry first.";
            return;
        }
        foreach (var inst in targets)
            _app.InstanceManager.SetInstanceNormalWindow(inst.AccountId, false);
        FooterStatusLbl.Text = $"Embedded {targets.Count} window(s) back into Fleet.";
    }

    private List<InstanceState> GetEffectiveTargetInstances()
    {
        var selected = GetSelectedFleetInstances();
        if (selected.Count > 0) return selected;

        string selGroup = GroupFilterCombo?.SelectedItem?.ToString() ?? "All Groups";
        return _app.InstanceManager.Instances
            .Where(i => selGroup == "All Groups" ||
                (string.IsNullOrWhiteSpace(i.GroupName) ? "Default" : i.GroupName.Trim())
                .Equals(selGroup, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private string GetScopeSummaryText()
    {
        var selected = GetSelectedFleetInstances();
        if (selected.Count == 1) return selected[0].VisibleAccountName;
        if (selected.Count > 1) return $"{selected.Count} selected";
        string selGroup = GroupFilterCombo?.SelectedItem?.ToString() ?? "All Groups";
        return selGroup == "All Groups" ? "All Accounts" : $"Group: {selGroup}";
    }

    private void SyncRightPanelFromSelection()
    {
        if (_isInitializingUi || _isSyncingRightPanel || JoinPlaceIdBox == null) return;
        _isSyncingRightPanel = true;
        _rightPanelEditedByUser = false;
        try
        {
            var selected = GetSelectedFleetInstances();
            var cfg = _app.ConfigStore.Config;
            long displayPlace = cfg.DefaultPlaceId;
            string displayJob = cfg.LastJoinJobId;
            bool isMixedPlaces = false;

            if (selected.Count > 0)
            {
                var accs = selected
                    .Select(s => cfg.Accounts.FirstOrDefault(a => a.Id == s.AccountId))
                    .Where(a => a != null)
                    .Cast<AccountConfig>()
                    .ToList();

                var distinctPlaces = accs
                    .Select(a => a.TargetPlaceId > 0 ? a.TargetPlaceId : cfg.DefaultPlaceId)
                    .Distinct()
                    .ToList();

                var distinctJobs = accs
                    .Select(a => a.TargetPlaceId > 0
                        ? (a.TargetJobId ?? "")
                        : (!string.IsNullOrEmpty(a.TargetJobId) ? a.TargetJobId : (cfg.LastJoinJobId ?? "")))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (distinctPlaces.Count == 1)
                {
                    displayPlace = distinctPlaces[0];
                    displayJob = distinctJobs.Count == 1 ? distinctJobs[0] : "";
                }
                else
                {
                    isMixedPlaces = true;
                    displayPlace = 0;
                    displayJob = "";
                }

                RightScopeLbl.Text = selected.Count == 1
                    ? $"Applies to: {selected[0].VisibleAccountName} (Selected)"
                    : (isMixedPlaces
                        ? $"Applies to: {selected.Count} Selected (Each own game)"
                        : $"Applies to: {selected.Count} Selected Account(s)");
                RightScopeLbl.Foreground = (Brush)Application.Current.Resources["AccentHoverColor"];
                RightScopeBorder.BorderBrush = (Brush)Application.Current.Resources["AccentColor"];
                JoinServerBtn.Content = selected.Count == 1 ? "Join Server (1 Selected)" : $"Join Server ({selected.Count} Selected)";
            }
            else
            {
                string grp = GroupFilterCombo?.SelectedItem?.ToString() ?? "All Groups";
                RightScopeLbl.Text = grp == "All Groups"
                    ? "Applies to: All Accounts (nothing selected)"
                    : $"Applies to: All in Group '{grp}'";
                RightScopeLbl.Foreground = (Brush)Application.Current.Resources["StatusSuccess"];
                RightScopeBorder.BorderBrush = (Brush)Application.Current.Resources["BorderColor"];
                JoinServerBtn.Content = grp == "All Groups" ? "Join Server (All)" : $"Join Server ({grp})";
            }

            JoinPlaceIdBox.Text = displayPlace > 0 ? displayPlace.ToString() : "";
            JoinJobIdBox.Text = displayJob ?? "";
            if (isMixedPlaces)
                PlaceTitleLbl.Text = "Mixed Games (Per-Account)";
            else
                _ = UpdatePlaceTitleAsync(displayPlace);
            SyncSelectionActionStates();
        }
        finally
        {
            _isSyncingRightPanel = false;
        }
    }

    private void SyncSelectionActionStates()
    {
        if (_isInitializingUi || _app == null) return;

        var dashSel = GetSelectedFleetInstances();
        bool hasDashSel = dashSel.Count > 0;
        bool hasDashRunning = dashSel.Any(i => i.Pid > 0);
        if (EditAcctBtn != null) EditAcctBtn.IsEnabled = dashSel.Count == 1;
        if (ToggleExecBtn != null) ToggleExecBtn.IsEnabled = hasDashSel;
        if (StartNormalSelBtn != null) StartNormalSelBtn.IsEnabled = hasDashSel;
        if (RemoveAcctBtn != null) RemoveAcctBtn.IsEnabled = hasDashSel;
        if (OpenBrowserSelBtn != null) OpenBrowserSelBtn.IsEnabled = dashSel.Count == 1;
        if (SetAliasBtn != null) SetAliasBtn.IsEnabled = hasDashSel;
        if (SetDescBtn != null) SetDescBtn.IsEnabled = hasDashSel;
        if (StopSelBtn != null) StopSelBtn.IsEnabled = hasDashRunning;

        var telSel = TelemetryGrid?.SelectedItems.Cast<InstanceState>().ToList() ?? new List<InstanceState>();
        bool hasTelSel = telSel.Count > 0;
        bool hasTelRunning = telSel.Any(i => i.Pid > 0);
        if (StartSelTelBtn != null) StartSelTelBtn.IsEnabled = hasTelSel;
        if (RestartSelTelBtn != null) RestartSelTelBtn.IsEnabled = hasTelRunning;
        if (StopSelTelBtn != null) StopSelTelBtn.IsEnabled = hasTelRunning;
        if (ToggleAutoRestartTelBtn != null) ToggleAutoRestartTelBtn.IsEnabled = hasTelSel;
    }

    private void ApplyRightPanelPlaceToScope(long placeId, string jobId, bool updatePlace, bool updateJob)
    {
        var selected = GetSelectedFleetInstances();
        var cfg = _app.ConfigStore.Config;

        if (selected.Count > 0)
        {
            foreach (var inst in selected)
            {
                var acc = cfg.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
                if (acc == null) continue;
                if (updatePlace)
                {
                    acc.TargetPlaceId = placeId;
                    if (inst.Pid == 0)
                        inst.PlaceId = placeId > 0 ? placeId : cfg.DefaultPlaceId;
                }
                if (updateJob)
                    acc.TargetJobId = jobId ?? string.Empty;
            }
        }
        else
        {
            if (updatePlace) cfg.DefaultPlaceId = placeId;
            if (updateJob) cfg.LastJoinJobId = jobId ?? string.Empty;

            foreach (var acc in cfg.Accounts)
            {
                if (updatePlace) acc.TargetPlaceId = 0; // inherit Global Default
                if (updateJob) acc.TargetJobId = string.Empty;
            }
            foreach (var inst in _app.InstanceManager.Instances)
            {
                if (inst.Pid == 0 && updatePlace)
                    inst.PlaceId = placeId;
            }
        }

        _app.ConfigStore.Save();
    }

    private void JoinServer_Click(object s, RoutedEventArgs e)
    {
        var targets = GetEffectiveTargetInstances()
            .Where(i => _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == i.AccountId)?.Enabled ?? true)
            .ToList();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "No enabled accounts available to join.";
            return;
        }

        _ = long.TryParse(JoinPlaceIdBox.Text.Trim(), out long placeId);
        string jobId = JoinJobIdBox.Text.Trim();

        // Only force-override every target with the right-bar Place/Job if the user actually set a Place/Job there
        // or all selected accounts already share one PlaceId. Otherwise launch each account into its own assigned game.
        bool forceExplicitTarget = _rightPanelEditedByUser || placeId > 0;
        if (_rightPanelEditedByUser)
        {
            ApplyRightPanelPlaceToScope(placeId, jobId, updatePlace: placeId > 0, updateJob: true);
            if (placeId > 0) _ = UpdatePlaceTitleAsync(placeId);
            _rightPanelEditedByUser = false;
        }

        long overridePlace = forceExplicitTarget && placeId > 0 ? placeId : 0;
        string? overrideJob = forceExplicitTarget ? jobId : null;

        FooterStatusLbl.Text = overridePlace > 0
            ? $"Joining Place {overridePlace}{(string.IsNullOrEmpty(jobId) ? "" : " (Job " + jobId + ")")} with {targets.Count} account(s) ({GetScopeSummaryText()})..."
            : $"Launching {targets.Count} account(s) into their configured games ({GetScopeSummaryText()})...";

        _ = Task.Run(async () =>
        {
            foreach (var inst in targets.OrderBy(t => t.IsCleanIsolated))
                await _app.InstanceManager.LaunchAccountAsync(inst.AccountId, overridePlace, overrideJob);
        });
    }

    private async void FollowUser_Click(object s, RoutedEventArgs e)
    {
        string targetUser = FollowUsernameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetUser))
        {
            FooterStatusLbl.Text = "Enter a Roblox Username to follow.";
            return;
        }

        _app.ConfigStore.Config.LastFollowUsername = targetUser;
        _app.ConfigStore.Save();

        var targets = GetEffectiveTargetInstances()
            .Where(i => _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == i.AccountId)?.Enabled ?? true)
            .ToList();
        if (targets.Count == 0)
        {
            FooterStatusLbl.Text = "No enabled accounts available to follow into server.";
            return;
        }

        FooterStatusLbl.Text = $"Looking up live server for '{targetUser}' ({GetScopeSummaryText()})...";
        string? observerCookie = null;
        var firstAcc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == targets[0].AccountId && a.HasCookie)
                       ?? _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.HasCookie);
        if (firstAcc != null)
            observerCookie = Native.DpapiHelper.UnprotectString(firstAcc.EncryptedCookie);

        var res = await _app.AuthService.ResolveFollowTargetAsync(targetUser, observerCookie);
        if (!res.Found)
        {
            FooterStatusLbl.Text = $"Follow failed: {res.Error}";
            return;
        }

        if (res.PlaceId > 0)
        {
            _isSyncingRightPanel = true;
            JoinPlaceIdBox.Text = res.PlaceId.ToString();
            JoinJobIdBox.Text = res.JobId;
            _isSyncingRightPanel = false;
            ApplyRightPanelPlaceToScope(res.PlaceId, res.JobId, updatePlace: true, updateJob: true);
            _ = UpdatePlaceTitleAsync(res.PlaceId);
        }

        FooterStatusLbl.Text = res.PlaceId > 0
            ? $"Following {res.TargetUsername} in Place {res.PlaceId} ({targets.Count} accounts)..."
            : $"Requesting FollowUser for {res.TargetUsername} (ID {res.TargetUserId})...";

        _ = Task.Run(async () =>
        {
            foreach (var inst in targets.OrderBy(t => t.IsCleanIsolated))
                await _app.InstanceManager.LaunchAccountAsync(inst.AccountId, res.PlaceId, res.JobId, res.TargetUserId);
        });
    }

    private void SaveCapturedCookieAccount(string rawCookie, RobloxCookieInfo? info, string? plainPassword = null)
    {
        if (string.IsNullOrWhiteSpace(rawCookie)) return;

        string encrypted = Native.DpapiHelper.ProtectString(rawCookie);
        var existing = info != null && info.UserId > 0
            ? _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.UserId == info.UserId)
            : null;

        if (existing != null)
        {
            existing.EncryptedCookie = encrypted;
            if (!string.IsNullOrEmpty(plainPassword))
                existing.EncryptedPassword = Native.DpapiHelper.ProtectString(plainPassword);
            if (info != null)
            {
                existing.Username = info.Username;
                existing.DisplayName = info.DisplayName;
            }
            FooterStatusLbl.Text = $"Refreshed browser session cookie for {_app.InstanceManager.GetDisplayAccountName(existing.Id)}.";
        }
        else
        {
            var acc = new AccountConfig
            {
                Username = info?.Username ?? "RobloxUser",
                DisplayName = info?.DisplayName ?? "",
                UserId = info?.UserId ?? 0,
                EncryptedCookie = encrypted,
                EncryptedPassword = string.IsNullOrEmpty(plainPassword) ? string.Empty : Native.DpapiHelper.ProtectString(plainPassword),
                TargetPlaceId = _app.ConfigStore.Config.DefaultPlaceId
            };
            _app.ConfigStore.Config.Accounts.Add(acc);
            string shownName = _app.ConfigStore.Config.HideUsernames
                ? new string('•', Math.Clamp(acc.Username.Length, 6, 12))
                : acc.Username;
            FooterStatusLbl.Text = $"Added account '{shownName}' via browser login.";
        }
        _app.ConfigStore.Save();
        RefreshAccountsViews();
        RebuildMiniGridTiles();
    }

    private async void AddAccountBrowser_Click(object s, RoutedEventArgs e)
    {
        var bulkDlg = new BulkBrowserLoginDialog { Owner = this };
        if (bulkDlg.ShowDialog() != true) return;

        if (bulkDlg.OpenManualBlank)
        {
            bool savePwd = _app.ConfigStore.Config.AutoReLoginExpiredAccounts;
            var bw = new BrowserLoginWindow(_app.AuthService, captureLoginMode: true, accountKey: "new_login", rememberPassword: savePwd) { Owner = this };
            if (bw.ShowDialog() == true && !string.IsNullOrEmpty(bw.CapturedCookie))
                SaveCapturedCookieAccount(bw.CapturedCookie, bw.CapturedInfo, savePwd ? bw.CapturedPassword : null);
            return;
        }

        var creds = bulkDlg.ParsedCredentials;
        if (creds.Count == 0) return;

        FooterStatusLbl.Text = $"Opening {creds.Count} auto-login browser window(s)...";
        var workArea = SystemParameters.WorkArea;
        int winW = creds.Count > 1 ? 660 : 940;
        int winH = creds.Count > 1 ? 680 : 740;

        for (int i = 0; i < creds.Count; i++)
        {
            var cred = creds[i];
            var bw = new BrowserLoginWindow(
                _app.AuthService,
                captureLoginMode: true,
                accountKey: cred.Username,
                autoUsername: cred.Username,
                autoPassword: cred.Password,
                autoSubmitLogin: bulkDlg.AutoSubmitLogin);

            if (bulkDlg.TileWindows && creds.Count > 1)
            {
                bw.WindowStartupLocation = WindowStartupLocation.Manual;
                bw.Width = Math.Min(winW, workArea.Width - 20);
                bw.Height = Math.Min(winH, workArea.Height - 20);
                int cols = Math.Max(1, (int)(workArea.Width / Math.Max(380, winW * 0.72)));
                int col = i % cols;
                int row = (i / cols) % 3;
                double stepX = Math.Max(60, (workArea.Width - bw.Width) / Math.Max(1, cols - 1));
                bw.Left = Math.Min(workArea.Right - bw.Width, workArea.Left + col * stepX);
                bw.Top = Math.Min(workArea.Bottom - bw.Height, workArea.Top + 16 + row * 65);
            }
            else
            {
                bw.Owner = this;
                bw.Width = winW;
                bw.Height = winH;
            }

            bw.AccountCaptured += (cookie, info) => Dispatcher.BeginInvoke(() =>
                SaveCapturedCookieAccount(cookie, info, _app.ConfigStore.Config.AutoReLoginExpiredAccounts ? cred.Password : null));
            bw.Show();

            if (i < creds.Count - 1)
                await Task.Delay(250);
        }
    }

    private void OpenSelectedBrowser_Click(object s, RoutedEventArgs e)
    {
        var sel = GetSelectedFleetInstances().FirstOrDefault();
        if (sel == null)
        {
            AddAccountBrowser_Click(s, e);
            return;
        }
        OpenBrowserForAccountId(sel.AccountId);
    }

    private void OpenBrowserForAccountId(string accountId)
    {
        var acc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == accountId);
        if (acc == null) return;
        string plain = Native.DpapiHelper.UnprotectString(acc.EncryptedCookie);
        var bw = new BrowserLoginWindow(_app.AuthService, captureLoginMode: false, accountKey: acc.Username, preInjectCookie: plain)
        {
            Owner = this
        };
        if (bw.ShowDialog() == true && !string.IsNullOrEmpty(bw.CapturedCookie))
        {
            acc.EncryptedCookie = Native.DpapiHelper.ProtectString(bw.CapturedCookie);
            _app.ConfigStore.Save();
            FooterStatusLbl.Text = $"Updated cookie for {_app.InstanceManager.GetDisplayAccountName(acc.Id)}.";
        }
    }

    private void RemoveSelectedFleet_Click(object s, RoutedEventArgs e)
    {
        var targets = GetSelectedFleetInstances();
        if (targets.Count == 0) return;
        foreach (var inst in targets)
        {
            _app.InstanceManager.KillInstance(inst.AccountId, clearDesired: true, reason: "Account removed");
            _app.ConfigStore.Config.Accounts.RemoveAll(a => a.Id == inst.AccountId);
        }
        _app.ConfigStore.Save();
        RefreshAccountsViews();
    }

    private void HideUsernames_Changed(object s, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        bool hide = s == HideUsernamesSettingsChk
            ? HideUsernamesSettingsChk.IsChecked == true
            : HideUsernamesChk.IsChecked == true;

        _isInitializingUi = true;
        HideUsernamesChk.IsChecked = hide;
        HideUsernamesSettingsChk.IsChecked = hide;
        _isInitializingUi = false;

        _app.ConfigStore.Config.HideUsernames = hide;
        _app.ConfigStore.Save();
        foreach (var inst in _app.InstanceManager.Instances)
        {
            inst.IsNameRevealed = false;
            inst.HideUsernames = hide;
        }
        _app.InstanceManager.NotifyLogDisplaysChanged();
        UpdateFocusBannerText();
        RebuildMiniGridTiles();
        PotassiumView.RefreshStatusAndTargets();
    }

    private void ToggleRevealForInstance(InstanceState inst)
    {
        if (!_app.ConfigStore.Config.HideUsernames) return;
        inst.IsNameRevealed = !inst.IsNameRevealed;
        _app.InstanceManager.NotifyLogDisplaysChanged();
        UpdateFocusBannerText();
        PotassiumView.RefreshStatusAndTargets();
    }

    private void RevealAccountName_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is InstanceState inst)
            ToggleRevealForInstance(inst);
    }

    private void FocusBannerLbl_MouseLeftButtonUp(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        string? fid = _app.InstanceManager.FocusedAccountId;
        if (string.IsNullOrWhiteSpace(fid)) return;
        var target = _app.InstanceManager.FindByAccountId(fid);
        if (target != null)
            ToggleRevealForInstance(target);
    }

    private void WatchdogLogList_PreviewMouseLeftButtonUp(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!_app.ConfigStore.Config.HideUsernames) return;
        if (WatchdogLogList.SelectedItem is WatchdogLogEntry entry && !string.IsNullOrWhiteSpace(entry.AccountId))
        {
            var inst = _app.InstanceManager.FindByAccountId(entry.AccountId);
            if (inst != null) ToggleRevealForInstance(inst);
        }
    }

    private void UpdateFocusBannerText(InstanceState? target = null)
    {
        if (FocusBannerLbl == null) return;
        if (target == null && !string.IsNullOrWhiteSpace(_app.InstanceManager.FocusedAccountId))
            target = _app.InstanceManager.FindByAccountId(_app.InstanceManager.FocusedAccountId);
        if (target == null) return;
        FocusBannerLbl.Text = $"ENLARGED: {target.VisibleAccountName} (PID {target.PidDisplay} · {target.RobloxVersion})";
        FocusBannerLbl.Cursor = _app.ConfigStore.Config.HideUsernames ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;
    }

    private void SetAlias_Click(object s, RoutedEventArgs e)
    {
        string txt = QuickMetaBox.Text.Trim();
        var targets = GetEffectiveTargetInstances();
        foreach (var inst in targets)
        {
            var acc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
            if (acc != null) acc.Alias = txt;
        }
        _app.ConfigStore.Save();
        RefreshAccountsViews();
        FooterStatusLbl.Text = $"Updated Alias for {targets.Count} account(s) ({GetScopeSummaryText()}).";
    }

    private void SetDescription_Click(object s, RoutedEventArgs e)
    {
        string txt = QuickMetaBox.Text.Trim();
        var targets = GetEffectiveTargetInstances();
        foreach (var inst in targets)
        {
            var acc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
            if (acc != null) acc.Description = txt;
        }
        _app.ConfigStore.Save();
        RefreshAccountsViews();
        FooterStatusLbl.Text = $"Updated Description for {targets.Count} account(s) ({GetScopeSummaryText()}).";
    }

    private void ClearJobId_Click(object s, RoutedEventArgs e)
    {
        _isSyncingRightPanel = true;
        JoinJobIdBox.Text = string.Empty;
        _isSyncingRightPanel = false;
        _rightPanelEditedByUser = true;
        ApplyRightPanelPlaceToScope(0, string.Empty, updatePlace: false, updateJob: true);
        FooterStatusLbl.Text = $"Cleared Job ID ({GetScopeSummaryText()}).";
    }

    private void JoinPlaceIdBox_LostFocus(object s, RoutedEventArgs e)
    {
        if (_isInitializingUi || _isSyncingRightPanel) return;
        if (long.TryParse(JoinPlaceIdBox.Text.Trim(), out long p))
        {
            _rightPanelEditedByUser = true;
            ApplyRightPanelPlaceToScope(p, string.Empty, updatePlace: true, updateJob: false);
            _ = UpdatePlaceTitleAsync(p);
            FooterStatusLbl.Text = $"Updated Place ID {p} ({GetScopeSummaryText()}).";
        }
    }

    private void JoinJobIdBox_LostFocus(object s, RoutedEventArgs e)
    {
        if (_isInitializingUi || _isSyncingRightPanel) return;
        _rightPanelEditedByUser = true;
        ApplyRightPanelPlaceToScope(0, JoinJobIdBox.Text.Trim(), updatePlace: false, updateJob: true);
        FooterStatusLbl.Text = $"Updated Job ID ({GetScopeSummaryText()}).";
    }

    private async Task UpdatePlaceTitleAsync(long placeId)
    {
        if (placeId <= 0)
        {
            PlaceTitleLbl.Text = "Place ID & Server Join";
            return;
        }
        string name = await _app.AuthService.ResolvePlaceNameAsync(placeId);
        if (!string.IsNullOrWhiteSpace(name))
            PlaceTitleLbl.Text = name;
        else
            PlaceTitleLbl.Text = $"Place {placeId}";
    }

    private void RefreshSavedPlacePresets()
    {
        var items = new List<string> { "Presets..." };
        foreach (var sp in _app.ConfigStore.Config.SavedPlaces)
            items.Add($"{(string.IsNullOrWhiteSpace(sp.Name) ? sp.PlaceId.ToString() : sp.Name)} ({sp.PlaceId})");
        SavedPlaceCombo.ItemsSource = items;
        SavedPlaceCombo.SelectedIndex = 0;
    }

    private async void SavePlacePreset_Click(object s, RoutedEventArgs e)
    {
        if (!long.TryParse(JoinPlaceIdBox.Text.Trim(), out long p) || p <= 0) return;
        string name = await _app.AuthService.ResolvePlaceNameAsync(p);
        if (string.IsNullOrWhiteSpace(name)) name = $"Place {p}";

        var list = _app.ConfigStore.Config.SavedPlaces;
        list.RemoveAll(x => x.PlaceId == p);
        list.Insert(0, new SavedPlaceEntry { PlaceId = p, Name = name });
        _app.ConfigStore.Save();
        RefreshSavedPlacePresets();
        PlaceTitleLbl.Text = name;
        FooterStatusLbl.Text = $"Saved place preset: {name} ({p}).";
    }

    private void SavedPlaceCombo_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (_isInitializingUi || _isSyncingRightPanel || SavedPlaceCombo.SelectedIndex <= 0) return;
        int idx = SavedPlaceCombo.SelectedIndex - 1;
        var list = _app.ConfigStore.Config.SavedPlaces;
        if (idx >= 0 && idx < list.Count)
        {
            _isSyncingRightPanel = true;
            JoinPlaceIdBox.Text = list[idx].PlaceId.ToString();
            PlaceTitleLbl.Text = list[idx].Name;
            _isSyncingRightPanel = false;
            _rightPanelEditedByUser = true;
            ApplyRightPanelPlaceToScope(list[idx].PlaceId, string.Empty, updatePlace: true, updateJob: false);
            FooterStatusLbl.Text = $"Selected preset '{list[idx].Name}' ({GetScopeSummaryText()}).";
        }
    }

    // --- Account Management ---
    private void AddAccount_Click(object s, RoutedEventArgs e)
    {
        var dlg = new AccountDialog(null, _app.AuthService, _app.WeaoService) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _app.ConfigStore.Config.Accounts.Add(dlg.Result);
            _app.ConfigStore.Save();
            RefreshAccountsViews();
        }
    }

    private void RefreshAccountsViews()
    {
        _app.InstanceManager.SyncAccountsToInstances();
        RebuildMiniGridTiles();
        RefreshGroupChoices();
    }

    // --- WEAO / RDD Version Actions ---
    private async void RefreshWeao_Click(object s, RoutedEventArgs e) =>
        await _app.WeaoService.RefreshAsync(_app.ConfigStore.Config.SelectedExploitSlug);

    private async void MatchPotassiumBuild_Click(object s, RoutedEventArgs e)
    {
        string? reqHash = _app.WeaoService.ExecutorStatus?.RequiredRobloxVersion;
        if (string.IsNullOrWhiteSpace(reqHash)) return;
        NavVersionsBtn.IsChecked = true;
        await DownloadAndActivateVersionAsync(reqHash, setGlobal: true);
    }

    private async void DownloadCustomHash_Click(object s, RoutedEventArgs e) =>
        await DownloadAndActivateVersionAsync(CustomHashBox.Text.Trim(), setGlobal: false);

    private async void DownloadRowVersion_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is WeaoVersionEntry entry)
            await DownloadAndActivateVersionAsync(entry.VersionHash, setGlobal: false);
    }

    private void SetGlobalVersion_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is WeaoVersionEntry entry)
        {
            _app.ConfigStore.Config.GlobalRobloxVersion = entry.VersionHash;
            _app.ConfigStore.Save();
            RefreshWeaoBanner();
            FooterStatusLbl.Text = $"Global Roblox version set to {entry.VersionHash}.";
        }
    }

    private async Task DownloadAndActivateVersionAsync(string hash, bool setGlobal)
    {
        if (string.IsNullOrWhiteSpace(hash)) return;
        var progress = new Progress<(string status, double percent)>(p =>
        {
            DownloadStatusLbl.Text = p.status;
            DownloadProgressBar.Value = p.percent;
        });

        try
        {
            await _app.WeaoService.DownloadVersionAsync(hash, progress);
            if (setGlobal)
            {
                _app.ConfigStore.Config.GlobalRobloxVersion = hash;
                _app.ConfigStore.Save();
            }
            RefreshWeaoBanner();
        }
        catch (Exception ex)
        {
            DownloadStatusLbl.Text = "Error: " + ex.Message;
        }
    }

    // --- Potassium Replica Tab runs inside Controls/PotassiumReplicaView ---

    // --- Themes & Settings ---
    private void OpenThemesFolder_Click(object s, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ConfigStore.ThemesDir);
        Process.Start(new ProcessStartInfo { FileName = ConfigStore.ThemesDir, UseShellExecute = true });
    }

    private void ReloadThemes_Click(object s, RoutedEventArgs e)
    {
        _app.ThemeManager.ReloadThemes();
        BuildThemeCards();
        FooterStatusLbl.Text = $"Loaded {_app.ThemeManager.AllThemes.Count} themes.";
    }

    private void PerfSetting_Changed(object s, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        var cfg = _app.ConfigStore.Config;
        cfg.WatchdogEnabled = WatchdogEnabledChk.IsChecked == true;
        cfg.DetectInternetOutage = NetDetectChk.IsChecked == true;
        cfg.EnableEcoQoS = EcoQosChk.IsChecked == true;
        cfg.LowerBackgroundPriority = LowPrioChk.IsChecked == true;
        cfg.AutoTrimMemory = TrimMemChk.IsChecked == true;
        cfg.Disable3dRenderingInBackground = Disable3dChk.IsChecked == true;
        cfg.MuteBackgroundAudio = MuteAudioChk.IsChecked == true;
        cfg.StrictCleanBlockExecutorLaunch = StrictCleanGuardChk.IsChecked == true;
        cfg.AutoReLoginExpiredAccounts = AutoReLoginChk.IsChecked == true;
        cfg.AdoptExistingRobloxOnStartup = AdoptExistingChk.IsChecked == true;
        cfg.SkipAutoStartIfAlreadyValid = SkipAutoStartValidChk.IsChecked == true;
        _app.ConfigStore.Save();
        _app.InstanceManager.SyncAllProcessAudio();
    }

    private void HandleAccountReLoginRequired(InstanceState inst, string reason)
    {
        string shown = _app.InstanceManager.GetDisplayAccountName(inst.AccountId);
        _expiredBannerAccountId = inst.AccountId;
        ExpiredAlertLbl.Text = $"⚠ {shown}: Token/Cookie expired — Account needs Re-Login.";
        ExpiredAlertBanner.Visibility = Visibility.Visible;
        FooterStatusLbl.Text = $"Re-Login required for {shown} ({reason})";

        if (!_activeReLoginPrompts.Add(inst.AccountId))
            return;

        var acc = _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == inst.AccountId);
        if (acc != null && _app.ConfigStore.Config.AutoReLoginExpiredAccounts && !string.IsNullOrEmpty(acc.EncryptedPassword))
        {
            OpenInteractiveReLoginWindow(acc, autoSubmitWithSavedPassword: true, relaunchAfter: true);
            return;
        }

        try
        {
            var ask = MessageBox.Show(
                this,
                $"Token/Cookie expired for '{shown}'.\nThis account must be logged in again.\n\nOpen the Roblox login window now?",
                "Re-Login Required",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (ask == MessageBoxResult.Yes && acc != null)
            {
                OpenInteractiveReLoginWindow(acc, autoSubmitWithSavedPassword: !string.IsNullOrEmpty(acc.EncryptedPassword), relaunchAfter: true);
            }
            else
            {
                _activeReLoginPrompts.Remove(inst.AccountId);
            }
        }
        catch
        {
            _activeReLoginPrompts.Remove(inst.AccountId);
        }
    }

    private void OpenInteractiveReLoginWindow(AccountConfig acc, bool autoSubmitWithSavedPassword, bool relaunchAfter)
    {
        string savedPass = autoSubmitWithSavedPassword && !string.IsNullOrEmpty(acc.EncryptedPassword)
            ? Native.DpapiHelper.UnprotectString(acc.EncryptedPassword)
            : string.Empty;

        bool savePwd = _app.ConfigStore.Config.AutoReLoginExpiredAccounts;
        var bw = new BrowserLoginWindow(
            _app.AuthService,
            captureLoginMode: true,
            accountKey: string.IsNullOrWhiteSpace(acc.Username) ? acc.Id : acc.Username,
            autoUsername: acc.Username,
            autoPassword: string.IsNullOrEmpty(savedPass) ? null : savedPass,
            autoSubmitLogin: !string.IsNullOrEmpty(savedPass),
            rememberPassword: savePwd)
        {
            Owner = this
        };

        bw.Closed += (_, _) =>
        {
            _activeReLoginPrompts.Remove(acc.Id);
            if (!string.IsNullOrEmpty(bw.CapturedCookie))
            {
                SaveCapturedCookieAccount(bw.CapturedCookie, bw.CapturedInfo, savePwd ? bw.CapturedPassword : null);
                if (_expiredBannerAccountId == acc.Id)
                    ExpiredAlertBanner.Visibility = Visibility.Collapsed;
                if (relaunchAfter)
                    _ = _app.InstanceManager.LaunchAccountAsync(acc.Id, markDesired: true);
            }
        };
        bw.Show();
    }

    private void ExpiredBannerRelogin_Click(object s, RoutedEventArgs e)
    {
        var id = _expiredBannerAccountId;
        var acc = !string.IsNullOrWhiteSpace(id)
            ? _app.ConfigStore.Config.Accounts.FirstOrDefault(a => a.Id == id)
            : null;
        if (acc == null) return;
        OpenInteractiveReLoginWindow(acc, autoSubmitWithSavedPassword: !string.IsNullOrEmpty(acc.EncryptedPassword), relaunchAfter: true);
    }

    private void DismissExpiredBanner_Click(object s, RoutedEventArgs e)
    {
        ExpiredAlertBanner.Visibility = Visibility.Collapsed;
    }

    private void PerfText_LostFocus(object s, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        var cfg = _app.ConfigStore.Config;
        if (int.TryParse(BgFpsBox.Text, out int bf)) cfg.BackgroundFpsCap = Math.Clamp(bf, 1, 240);
        if (int.TryParse(FocusFpsBox.Text, out int ff)) cfg.FocusFpsCap = Math.Clamp(ff, 15, 240);
        if (int.TryParse(StaggerBox.Text, out int st)) cfg.StaggerLaunchSeconds = Math.Clamp(st, 0, 60);
        if (int.TryParse(HomeTimeoutBox.Text, out int ht)) cfg.HomeStuckGraceSeconds = Math.Clamp(ht, 10, 300);
        if (int.TryParse(SoftGraceBox.Text, out int sg)) cfg.SoftReconnectGraceSeconds = Math.Clamp(sg, 5, 180);
        _app.ConfigStore.Save();
    }

    private void CopyMcpConfig_Click(object s, RoutedEventArgs e)
    {
        Clipboard.SetText(McpSnippetBox.Text);
        FooterStatusLbl.Text = "Copied Antigravity MCP config JSON to clipboard!";
    }
}
