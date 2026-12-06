using System.Diagnostics;
using RobloxFleetManager.Native;
using RobloxFleetManager.Services;

namespace RobloxFleetManager;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("--hold-mutex", StringComparison.OrdinalIgnoreCase))
            return RunMutexHolder(args);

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

    private static int RunMutexHolder(string[] args)
    {
        int parentPid = args.Length > 1 && int.TryParse(args[1], out int p) ? p : 0;
        string readyName = args.Length > 2 ? args[2] : string.Empty;
        string keepName = args.Length > 3 ? args[3] : string.Empty;

        Win32Interop.AcquireMultiRobloxLocks(out var handles);
        if (!string.IsNullOrWhiteSpace(readyName))
        {
            try
            {
                using var readyEv = EventWaitHandle.OpenExisting(readyName);
                readyEv.Set();
            }
            catch { }
        }

        EventWaitHandle? keepEv = null;
        if (!string.IsNullOrWhiteSpace(keepName))
        {
            try { keepEv = new EventWaitHandle(false, EventResetMode.ManualReset, keepName); } catch { }
        }

        Process? parentProc = null;
        if (parentPid > 0)
        {
            try { parentProc = Process.GetProcessById(parentPid); } catch { }
        }

        bool keepOpen = false;
        while (true)
        {
            if (keepEv != null && keepEv.WaitOne(0))
                keepOpen = true;

            bool parentExited = true;
            if (parentProc != null)
            {
                try { parentExited = parentProc.HasExited; } catch { parentExited = true; }
            }

            if (parentExited)
            {
                if (!keepOpen)
                    break;

                int robloxCount = 0;
                try
                {
                    var procs = Process.GetProcessesByName("RobloxPlayerBeta");
                    robloxCount = procs.Length;
                    foreach (var pr in procs) pr.Dispose();
                }
                catch { }

                if (robloxCount <= 1)
                    break;
            }

            Thread.Sleep(450);
        }

        keepEv?.Dispose();
        parentProc?.Dispose();
        GC.KeepAlive(handles);
        return 0;
    }
}
