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

        Win32Interop.AcquireMultiRobloxLocks(out nint hMutex, out nint hEvent, out bool ownsMutex);
        EventWaitHandle? ownerMarker = null;

        void MarkOwned()
        {
            ownsMutex = true;
            try
            {
                ownerMarker ??= new EventWaitHandle(true, EventResetMode.ManualReset, Win32Interop.FleetMutexOwnerMarkerName);
                ownerMarker.Set();
            }
            catch { }
        }

        if (ownsMutex)
            MarkOwned();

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

        while (true)
        {
            if (!ownsMutex && hMutex != 0)
            {
                // Keep waiting on this exact thread (Win32 mutex thread affinity!) so we immediately
                // claim ROBLOX_singletonMutex if an earlier holder or stray Roblox process releases it.
                if (Win32Interop.TryAcquireMutexNow(hMutex, 350))
                    MarkOwned();
            }
            else
            {
                Thread.Sleep(400);
            }

            bool parentExited = true;
            if (parentProc != null)
            {
                try { parentExited = parentProc.HasExited; } catch { parentExited = true; }
            }

            if (parentExited)
            {
                int robloxCount = 0;
                try
                {
                    var procs = Process.GetProcessesByName("RobloxPlayerBeta");
                    robloxCount = procs.Length;
                    foreach (var pr in procs) pr.Dispose();
                }
                catch { }

                // Never drop ROBLOX_singletonMutex while ANY RobloxPlayerBeta is still running;
                // otherwise even 1 remaining client immediately grabs the mutex and breaks future launches.
                if (robloxCount == 0)
                    break;
            }
        }

        try { ownerMarker?.Reset(); } catch { }
        ownerMarker?.Dispose();
        keepEv?.Dispose();
        parentProc?.Dispose();

        if (ownsMutex && hMutex != 0)
        {
            try { Win32Interop.ReleaseMutex(hMutex); } catch { }
        }
        if (hMutex != 0) Win32Interop.CloseHandle(hMutex);
        if (hEvent != 0) Win32Interop.CloseHandle(hEvent);
        return 0;
    }
}
