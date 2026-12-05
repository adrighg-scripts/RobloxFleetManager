using System.Windows;
using RobloxFleetManager.Services;

namespace RobloxFleetManager;

public partial class App : Application
{
    public ConfigStore ConfigStore { get; private set; } = null!;
    public ThemeManager ThemeManager { get; private set; } = null!;
    public WeaoRddService WeaoService { get; private set; } = null!;
    public RobloxAuthService AuthService { get; private set; } = null!;
    public InstanceManager InstanceManager { get; private set; } = null!;
    public WatchdogService WatchdogService { get; private set; } = null!;
    public BridgeServer BridgeServer { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ConfigStore = new ConfigStore();
        ExecutorDiscoveryService.InitializeAndDiscover(ConfigStore.Config);
        ConfigStore.Save();
        ThemeManager = new ThemeManager(ConfigStore);
        ThemeManager.ApplyTheme(ConfigStore.Config.SelectedTheme);

        WeaoService = new WeaoRddService();
        AuthService = new RobloxAuthService();
        InstanceManager = new InstanceManager(ConfigStore, WeaoService, AuthService);
        WatchdogService = new WatchdogService(ConfigStore, InstanceManager);
        BridgeServer = new BridgeServer(ConfigStore, InstanceManager, WeaoService, WatchdogService, ThemeManager);
        BridgeServer.Start();

        if (ConfigStore.Config.AutoDeployPotassiumBridge)
        {
            try { PotassiumBridgeDeployer.DeployBridgeScript(ConfigStore.Config); } catch { }
        }

        _ = WeaoService.RefreshAsync(ConfigStore.Config.SelectedExploitSlug);

        var main = new MainWindow(this);
        MainWindow = main;
        main.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        BridgeServer?.Dispose();
        WatchdogService?.Dispose();
        InstanceManager?.Dispose();
        base.OnExit(e);
    }
}
