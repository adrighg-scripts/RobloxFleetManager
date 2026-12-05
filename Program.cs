using RobloxFleetManager.Services;

namespace RobloxFleetManager;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("--mcp", StringComparison.OrdinalIgnoreCase))
        {
            int port = 48910;
            if (args.Length > 1 && int.TryParse(args[1], out int parsed))
                port = parsed;
            return McpStdioServer.RunAsync(port).GetAwaiter().GetResult();
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
