using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace RobloxFleetManager.Native;

public static class Win32Interop
{
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;

    public const uint WS_CHILD = 0x40000000;
    public const uint WS_VISIBLE = 0x10000000;
    public const uint WS_POPUP = 0x80000000;
    public const uint WS_CAPTION = 0x00C00000;
    public const uint WS_THICKFRAME = 0x00040000;
    public const uint WS_MINIMIZEBOX = 0x00020000;
    public const uint WS_MAXIMIZEBOX = 0x00010000;
    public const uint WS_SYSMENU = 0x00080000;

    public const uint WS_EX_APPWINDOW = 0x00040000;
    public const uint WS_EX_TOOLWINDOW = 0x00000080;
    public const uint WS_EX_NOACTIVATE = 0x08000000;

    public static readonly nint HWND_TOP = 0;
    public static readonly nint HWND_BOTTOM = 1;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;

    public const uint PROCESS_SET_QUOTA = 0x0100;
    public const uint PROCESS_SET_INFORMATION = 0x0200;
    public const uint PROCESS_QUERY_INFORMATION = 0x0400;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    public const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;
    public const uint NORMAL_PRIORITY_CLASS = 0x00000020;

    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    // DWM Thumbnail flags
    public const uint DWM_TNP_RECTDESTINATION = 0x00000001;
    public const uint DWM_TNP_OPACITY = 0x00000004;
    public const uint DWM_TNP_VISIBLE = 0x00000008;
    public const uint DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fSourceClientAreaOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    public delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("dwmapi.dll")]
    public static extern int DwmRegisterThumbnail(nint hwndDestination, nint hwndSource, out nint phThumbnailId);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUnregisterThumbnail(nint hThumbnailId);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUpdateThumbnailProperties(nint hThumbnailId, ref DWM_THUMBNAIL_PROPERTIES ptnProperties);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsZoomed(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(nint hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    public static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    public static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    public const uint WAIT_OBJECT_0 = 0x00000000;
    public const uint WAIT_ABANDONED = 0x00000080;
    public const uint WAIT_TIMEOUT = 0x00000102;
    private const int ERROR_ALREADY_EXISTS = 183;
    public const string MultiRobloxMutexName = "ROBLOX_singletonMutex";
    public const string MultiRobloxEventName = "ROBLOX_singletonEvent";
    public const string FleetMutexOwnerMarkerName = "Local\\RFM_MutexOwnerActive";

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern nint CreateMutex(nint lpMutexAttributes, bool bInitialOwner, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool ReleaseMutex(nint hMutex);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern nint CreateEvent(nint lpEventAttributes, bool bManualReset, bool bInitialState, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(nint hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(nint hProcess, uint dwPriorityClass);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(nint hProcess, int ProcessInformationClass, ref PROCESS_POWER_THROTTLING_STATE ProcessInformation, int ProcessInformationSize);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(nint hProcess);

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    private class TaskbarListCom { }

    [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(nint hwnd);
        void DeleteTab(nint hwnd);
        void ActivateTab(nint hwnd);
        void SetActiveAlt(nint hwnd);
    }

    private static readonly object _taskbarLock = new();
    private static ITaskbarList? _taskbarList;

    public static void ApplyToolWindowStyles(nint hwnd, bool noActivate, bool setToolWindow = true)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return;
        try
        {
            nint ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            long desiredLong = (long)ex;
            if (setToolWindow)
                desiredLong = (desiredLong | WS_EX_TOOLWINDOW) & ~(long)WS_EX_APPWINDOW;
            else
                desiredLong &= ~(long)WS_EX_TOOLWINDOW;

            if (noActivate) desiredLong |= WS_EX_NOACTIVATE;
            else desiredLong &= ~(long)WS_EX_NOACTIVATE;

            nint desired = (nint)desiredLong;
            if (ex != desired)
            {
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, desired);
                SetWindowPos(hwnd, 0, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }
        }
        catch { }
    }

    public static void SnapOffscreenImmediate(nint hwnd, int width, int height, bool setToolWindow = true)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return;
        ApplyToolWindowStyles(hwnd, noActivate: true, setToolWindow: setToolWindow);
        SetWindowPos(hwnd, HWND_BOTTOM, -16000, -16000, Math.Max(640, width), Math.Max(360, height),
            SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public static void RemoveFromTaskbar(nint hwnd, bool setToolWindow = true)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return;
        try
        {
            ApplyToolWindowStyles(hwnd, noActivate: true, setToolWindow: setToolWindow);

            lock (_taskbarLock)
            {
                if (_taskbarList == null)
                {
                    _taskbarList = (ITaskbarList)new TaskbarListCom();
                    _taskbarList.HrInit();
                }
                _taskbarList.DeleteTab(hwnd);
            }
        }
        catch { }
    }

    public static void HideWhenAppMinimized(nint robloxHwnd)
    {
        if (robloxHwnd == 0 || !IsWindow(robloxHwnd)) return;
        ApplyToolWindowStyles(robloxHwnd, noActivate: true);
        SetWindowPos(robloxHwnd, HWND_BOTTOM, -16000, -16000, 0, 0,
            SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static RECT GetPrimaryWorkArea()
    {
        var rc = new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        try { _ = SystemParametersInfo(0x0030, 0, ref rc, 0); } catch { }
        return rc;
    }

    public static void RestoreAppWindow(nint hwnd, int x, int y, int width, int height, bool keepIfAlreadyOnScreen = false)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return;
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9); // SW_RESTORE

        bool wasHiddenOrBorderless = true;
        try
        {
            if (GetWindowRect(hwnd, out var curRect))
            {
                nint curSt = GetWindowLongPtr(hwnd, GWL_STYLE);
                bool hasCaption = ((long)curSt & WS_CAPTION) != 0;
                bool onScreen = curRect.Left > -4000 && curRect.Top > -4000 && (curRect.Right - curRect.Left) >= 320;
                wasHiddenOrBorderless = !(hasCaption && onScreen);
            }

            nint st = GetWindowLongPtr(hwnd, GWL_STYLE);
            long desiredSt = (long)st | WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU;
            if ((long)st != desiredSt)
                SetWindowLongPtr(hwnd, GWL_STYLE, (nint)desiredSt);

            nint ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            long desiredLong = ((long)ex | WS_EX_APPWINDOW) & ~((long)WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
            if ((long)ex != desiredLong)
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, (nint)desiredLong);

            SetWindowPos(hwnd, 0, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

            lock (_taskbarLock)
            {
                if (_taskbarList == null)
                {
                    _taskbarList = (ITaskbarList)new TaskbarListCom();
                    _taskbarList.HrInit();
                }
                _taskbarList.AddTab(hwnd);
            }
        }
        catch { }

        ShowWindow(hwnd, 9);
        if (keepIfAlreadyOnScreen && !wasHiddenOrBorderless)
        {
            SetWindowPos(hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW | SWP_FRAMECHANGED);
        }
        else
        {
            SetWindowPos(hwnd, HWND_TOP, x, y, Math.Max(640, width), Math.Max(420, height), SWP_SHOWWINDOW | SWP_FRAMECHANGED);
        }
        try { SetForegroundWindow(hwnd); } catch { }
    }

    public static void BringWindowToFront(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return;
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9);
        SetWindowPos(hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        try { SetForegroundWindow(hwnd); } catch { }
    }

    /// <summary>
    /// Parks a Roblox window cleanly completely off-screen (e.g. -16000,-16000) at full 16:9 size (960x540)
    /// with WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, never visible on any monitor or behind MainWindow.
    /// </summary>
    public static void PositionAsBackgroundSource(nint robloxHwnd, int x, int y, int width, int height, bool hideTaskbar, bool setToolWindow = true)
    {
        if (robloxHwnd == 0 || !IsWindow(robloxHwnd)) return;
        if (IsIconic(robloxHwnd) || IsZoomed(robloxHwnd)) ShowWindow(robloxHwnd, 9); // SW_RESTORE

        // Restore standard overlapped frame if previously stripped during borderless Interactive Control
        nint st = GetWindowLongPtr(robloxHwnd, GWL_STYLE);
        long desiredSt = (long)st | WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU;
        if ((long)st != desiredSt)
        {
            SetWindowLongPtr(robloxHwnd, GWL_STYLE, (nint)desiredSt);
            SetWindowPos(robloxHwnd, 0, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        ApplyToolWindowStyles(robloxHwnd, noActivate: true, setToolWindow: setToolWindow);
        if (hideTaskbar) RemoveFromTaskbar(robloxHwnd, setToolWindow: setToolWindow);

        SetWindowPos(robloxHwnd, HWND_BOTTOM, x, y, Math.Max(640, width), Math.Max(360, height),
            SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public static void ParkStrayWindowsForProcess(int pid, int x, int y, int width, int height, bool hideTaskbar, bool setToolWindow = true)
    {
        if (pid <= 0) return;
        EnumWindows((hwnd, lParam) =>
        {
            _ = GetWindowThreadProcessId(hwnd, out uint wPid);
            if ((int)wPid != pid || !IsWindowVisible(hwnd)) return true;

            string cls = GetWindowClassName(hwnd);
            if (cls == "WINDOWSCLIENT")
            {
                if (GetWindowRect(hwnd, out var r) && (r.Left > -4000 || r.Top > -4000 || IsZoomed(hwnd) || IsIconic(hwnd)))
                    PositionAsBackgroundSource(hwnd, x, y, width, height, hideTaskbar, setToolWindow);
            }
            return true;
        }, 0);
    }

    /// <summary>
    /// Places the enlarged interactive Roblox window borderless and locked inside the Focus Viewport frame (cannot be dragged).
    /// </summary>
    public static void PositionAsFocusedWindow(nint robloxHwnd, int screenX, int screenY, int width, int height, bool activate = false)
    {
        if (robloxHwnd == 0 || !IsWindow(robloxHwnd)) return;
        if (IsIconic(robloxHwnd)) ShowWindow(robloxHwnd, 9);
        RemoveFromTaskbar(robloxHwnd);
        ApplyToolWindowStyles(robloxHwnd, noActivate: false);

        // Strip caption & resize frame so user cannot drag the enlarged game out of its viewport container
        nint st = GetWindowLongPtr(robloxHwnd, GWL_STYLE);
        long cleanSt = (long)st & ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
        if ((long)st != cleanSt)
            SetWindowLongPtr(robloxHwnd, GWL_STYLE, (nint)cleanSt);

        uint flags = (activate ? SWP_SHOWWINDOW : (SWP_SHOWWINDOW | SWP_NOACTIVATE)) | SWP_FRAMECHANGED;
        SetWindowPos(robloxHwnd, HWND_TOP, screenX, screenY, Math.Max(400, width), Math.Max(260, height), flags);
    }

    public static string GetWindowTitle(nint hwnd)
    {
        var sb = new StringBuilder(256);
        _ = GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string GetWindowClassName(nint hwnd)
    {
        var sb = new StringBuilder(64);
        _ = GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static nint FindMainRobloxWindow(int pid)
    {
        nint best = 0;
        EnumWindows((hwnd, lParam) =>
        {
            _ = GetWindowThreadProcessId(hwnd, out uint wPid);
            if ((int)wPid != pid) return true;
            if (!IsWindowVisible(hwnd)) return true;
            var sbClass = new StringBuilder(64);
            _ = GetClassName(hwnd, sbClass, sbClass.Capacity);
            string cls = sbClass.ToString();
            if (cls == "WINDOWSCLIENT")
            {
                best = hwnd;
                return false;
            }
            return true;
        }, 0);
        return best;
    }

    public static void ApplyBackgroundResourcePolicy(int pid, bool ecoMode, bool lowerPriority)
    {
        nint hProc = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == 0) return;
        try
        {
            SetPriorityClass(hProc, lowerPriority ? BELOW_NORMAL_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS);

            var throttling = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = ecoMode ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0
            };
            SetProcessInformation(hProc, ProcessPowerThrottling, ref throttling, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        }
        catch { }
        finally
        {
            CloseHandle(hProc);
        }
    }

    public static void TrimProcessMemory(int pid)
    {
        nint hProc = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_INFORMATION, false, pid);
        if (hProc == 0) return;
        try
        {
            EmptyWorkingSet(hProc);
        }
        catch { }
        finally
        {
            CloseHandle(hProc);
        }
    }

    public static bool AcquireMultiRobloxLocks(out List<nint> handles)
    {
        bool ok = AcquireMultiRobloxLocks(out nint hMutex, out nint hEvent, out bool _);
        handles = new List<nint>();
        if (hMutex != 0) handles.Add(hMutex);
        if (hEvent != 0) handles.Add(hEvent);
        return ok;
    }

    public static bool AcquireMultiRobloxLocks(out nint hMutex, out nint hEvent, out bool ownsMutex)
    {
        hEvent = CreateEvent(0, true, false, MultiRobloxEventName);
        hMutex = CreateMutex(0, true, MultiRobloxMutexName);
        int err = Marshal.GetLastWin32Error();
        ownsMutex = hMutex != 0 && err != ERROR_ALREADY_EXISTS;
        if (hMutex != 0 && !ownsMutex)
        {
            uint wait = WaitForSingleObject(hMutex, 0);
            ownsMutex = wait == WAIT_OBJECT_0 || wait == WAIT_ABANDONED;
        }
        return hMutex != 0;
    }

    public static bool TryAcquireMutexNow(nint hMutex, uint timeoutMs = 0)
    {
        if (hMutex == 0) return false;
        uint wait = WaitForSingleObject(hMutex, timeoutMs);
        return wait == WAIT_OBJECT_0 || wait == WAIT_ABANDONED;
    }

    public static bool IsFleetHoldingSingletonMutex()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(FleetMutexOwnerMarkerName);
            return ev.WaitOne(0);
        }
        catch
        {
            return false;
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(nint audioSessionGuid, uint streamFlags, out nint sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(nint audioSessionGuid, uint streamFlags, out nint audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingId);
        [PreserveSig] int SetGroupingParam(ref Guid groupingId, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(nint client);
        [PreserveSig] int UnregisterAudioSessionNotification(nint client);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    public static void SyncProcessAudioMutes(IReadOnlyDictionary<int, bool> pidToShouldMute)
    {
        if (pidToShouldMute.Count == 0) return;

        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            // 0 = eRender, 1 = DEVICE_STATE_ACTIVE
            if (enumerator.EnumAudioEndpoints(0, 1, out collection) != 0 || collection == null)
                return;

            collection.GetCount(out uint devCount);
            Guid mgrIid = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
            Guid emptyCtx = Guid.Empty;

            for (uint d = 0; d < devCount; d++)
            {
                IMMDevice? dev = null;
                IAudioSessionManager2? mgr = null;
                IAudioSessionEnumerator? sessionEnum = null;
                try
                {
                    if (collection.Item(d, out dev) != 0 || dev == null) continue;
                    if (dev.Activate(ref mgrIid, 23, 0, out object mgrObj) != 0 || mgrObj is not IAudioSessionManager2 asm) continue;
                    mgr = asm;
                    if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null) continue;

                    sessionEnum.GetCount(out int sessCount);
                    for (int i = 0; i < sessCount; i++)
                    {
                        IAudioSessionControl2? sc = null;
                        try
                        {
                            if (sessionEnum.GetSession(i, out sc) != 0 || sc == null) continue;
                            if (sc.GetProcessId(out uint pid) != 0 || pid == 0) continue;

                            if (pidToShouldMute.TryGetValue((int)pid, out bool wantMute) && sc is ISimpleAudioVolume vol)
                            {
                                if (vol.GetMute(out bool curMute) == 0 && curMute != wantMute)
                                    vol.SetMute(wantMute, ref emptyCtx);
                            }
                        }
                        catch { }
                        finally
                        {
                            if (sc != null) try { Marshal.ReleaseComObject(sc); } catch { }
                        }
                    }
                }
                catch { }
                finally
                {
                    if (sessionEnum != null) try { Marshal.ReleaseComObject(sessionEnum); } catch { }
                    if (mgr != null) try { Marshal.ReleaseComObject(mgr); } catch { }
                    if (dev != null) try { Marshal.ReleaseComObject(dev); } catch { }
                }
            }
        }
        catch { }
        finally
        {
            if (collection != null) try { Marshal.ReleaseComObject(collection); } catch { }
            if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
    }

    public static string? TryGetProcessCommandLine(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.MainModule?.FileName;
        }
        catch (Win32Exception) { return null; }
        catch { return null; }
    }
}
