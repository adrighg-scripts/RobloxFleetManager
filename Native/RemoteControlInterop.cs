using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RobloxFleetManager.Native;

/// <summary>
/// Captures offscreen/onscreen Roblox client viewports as crisp JPEG and dispatches either:
/// - Background Win32 window messages (never steals desktop mouse or foreground focus), or
/// - Optional Foreground SendInput mode (for raw 3D DirectInput camera rotation when away from PC).
/// </summary>
public static class RemoteControlInterop
{
    private const uint PW_CLIENTONLY = 0x00000001;
    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const uint SRCCOPY = 0x00CC0020;

    private const uint WM_ACTIVATE = 0x0006;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_KEYUP = 0x0101;
    private const uint WM_CHAR = 0x0102;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WM_MBUTTONUP = 0x0208;
    private const uint WM_MOUSEWHEEL = 0x020A;

    private const nint MK_LBUTTON = 0x0001;
    private const nint MK_RBUTTON = 0x0002;
    private const nint MK_MBUTTON = 0x0010;

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;

    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const uint KEYEVENTF_SCANCODE = 0x0008;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint hWnd, out Win32Interop.RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint hwnd, nint hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint hWnd, uint Msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleBitmap(nint hdc, int cx, int cy);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint ho);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(nint hdc, int x, int y, int cx, int cy, nint hdcSrc, int x1, int y1, uint rop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    private static nint MakeLParam(int low, int high)
    {
        return (nint)(((high & 0xFFFF) << 16) | (low & 0xFFFF));
    }

    /// <summary>
    /// Ensures an offscreen-parked Roblox window renders at crisp HD size (>= minWidth x 720) without showing it on screen.
    /// </summary>
    public static void EnsureOffscreenHdSize(nint hwnd, int targetWidth = 1280, int targetHeight = 720)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd) || Win32Interop.IsIconic(hwnd)) return;
        if (!Win32Interop.GetWindowRect(hwnd, out var wr)) return;
        if (!GetClientRect(hwnd, out var cr)) return;
        int cw = cr.Right - cr.Left;
        // Only resize if parked offscreen and currently smaller than requested HD stream width
        if (wr.Left < -3000 && cw < Math.Max(960, targetWidth - 40))
        {
            Win32Interop.SetWindowPos(
                hwnd,
                Win32Interop.HWND_BOTTOM,
                wr.Left,
                wr.Top,
                Math.Max(1280, targetWidth),
                Math.Max(720, targetHeight),
                Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE);
        }
    }

    public static byte[]? CaptureWindowJpeg(nint hwnd, int maxWidth = 1280, int quality = 85)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd) || Win32Interop.IsIconic(hwnd))
            return null;

        if (maxWidth == 0 || maxWidth >= 1000)
            EnsureOffscreenHdSize(hwnd, maxWidth == 0 ? 1600 : Math.Max(1280, maxWidth), maxWidth == 0 ? 900 : Math.Max(720, (int)Math.Round(maxWidth * 9.0 / 16.0)));

        if (!GetClientRect(hwnd, out var rc))
            return null;

        int srcW = rc.Right - rc.Left;
        int srcH = rc.Bottom - rc.Top;
        if (srcW < 32 || srcH < 32) return null;

        nint srcDc = 0;
        nint memDc = 0;
        nint hBmp = 0;
        nint oldBmp = 0;

        try
        {
            srcDc = GetDC(hwnd);
            if (srcDc == 0) return null;

            memDc = CreateCompatibleDC(srcDc);
            if (memDc == 0) return null;

            hBmp = CreateCompatibleBitmap(srcDc, srcW, srcH);
            if (hBmp == 0) return null;

            oldBmp = SelectObject(memDc, hBmp);

            bool captured = PrintWindow(hwnd, memDc, PW_CLIENTONLY | PW_RENDERFULLCONTENT);
            if (!captured)
                captured = PrintWindow(hwnd, memDc, PW_CLIENTONLY);
            if (!captured)
                captured = BitBlt(memDc, 0, 0, srcW, srcH, srcDc, 0, 0, SRCCOPY);
            if (!captured) return null;

            if (oldBmp != 0)
            {
                SelectObject(memDc, oldBmp);
                oldBmp = 0;
            }

            BitmapSource bmp = Imaging.CreateBitmapSourceFromHBitmap(
                hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());

            if (maxWidth > 120 && srcW > maxWidth)
            {
                double scale = (double)maxWidth / srcW;
                bmp = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));
            }
            bmp.Freeze();

            var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 35, 95) };
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
        finally
        {
            if (oldBmp != 0 && memDc != 0) SelectObject(memDc, oldBmp);
            if (hBmp != 0) DeleteObject(hBmp);
            if (memDc != 0) DeleteDC(memDc);
            if (srcDc != 0) ReleaseDC(hwnd, srcDc);
        }
    }

    public static bool EnsureWindowInteractive(nint hwnd)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return false;

        if (Win32Interop.IsIconic(hwnd))
            Win32Interop.ShowWindow(hwnd, 9);

        if (Win32Interop.GetWindowRect(hwnd, out var r))
        {
            if (r.Left < -3000 || r.Top < -3000)
            {
                var work = Win32Interop.GetPrimaryWorkArea();
                int w = Math.Max(960, Math.Min(1280, (work.Right - work.Left) - 80));
                int h = Math.Max(540, Math.Min(760, (work.Bottom - work.Top) - 80));
                int x = work.Left + Math.Max(20, ((work.Right - work.Left) - w) / 2);
                int y = work.Top + Math.Max(20, ((work.Bottom - work.Top) - h) / 2);
                Win32Interop.RestoreAppWindow(hwnd, x, y, w, h, keepIfAlreadyOnScreen: false);
            }
        }

        if (GetForegroundWindow() != hwnd)
        {
            Win32Interop.BringWindowToFront(hwnd);
            Thread.Sleep(20);
        }

        return true;
    }

    private static bool TryGetClientCoords(nint hwnd, double normX, double normY, out int cx, out int cy, out POINT screenPt)
    {
        cx = 0;
        cy = 0;
        screenPt = default;
        if (!GetClientRect(hwnd, out var rc)) return false;
        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        if (w <= 0 || h <= 0) return false;

        cx = (int)Math.Round(Math.Clamp(normX, 0.0, 1.0) * (w - 1));
        cy = (int)Math.Round(Math.Clamp(normY, 0.0, 1.0) * (h - 1));
        screenPt = new POINT { X = cx, Y = cy };
        return ClientToScreen(hwnd, ref screenPt);
    }

    public static void SendMouseAction(
        nint hwnd,
        string action,
        double normX,
        double normY,
        string button = "left",
        int dx = 0,
        int dy = 0,
        int wheelDelta = 0,
        bool backgroundOnly = true)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return;

        string act = (action ?? "").Trim().ToLowerInvariant();
        string btn = (button ?? "left").Trim().ToLowerInvariant();

        if (backgroundOnly)
        {
            if (Win32Interop.IsIconic(hwnd))
                Win32Interop.ShowWindow(hwnd, 9);

            if (!TryGetClientCoords(hwnd, normX, normY, out int cx, out int cy, out var screenPt))
                return;

            nint lp = MakeLParam(cx, cy);
            nint mk = btn switch { "right" => MK_RBUTTON, "middle" => MK_MBUTTON, _ => MK_LBUTTON };
            uint msgDown = btn switch { "right" => WM_RBUTTONDOWN, "middle" => WM_MBUTTONDOWN, _ => WM_LBUTTONDOWN };
            uint msgUp = btn switch { "right" => WM_RBUTTONUP, "middle" => WM_MBUTTONUP, _ => WM_LBUTTONUP };

            // Activate Roblox's own internal input message handler without moving OS cursor or stealing foreground focus
            PostMessage(hwnd, WM_ACTIVATE, 1, 0);

            switch (act)
            {
                case "mousemove":
                case "move":
                    PostMessage(hwnd, WM_MOUSEMOVE, btn == "right" ? MK_RBUTTON : (btn == "left_held" ? MK_LBUTTON : 0), lp);
                    break;
                case "mousedown":
                case "down":
                    PostMessage(hwnd, WM_MOUSEMOVE, 0, lp);
                    PostMessage(hwnd, msgDown, mk, lp);
                    break;
                case "mouseup":
                case "up":
                    PostMessage(hwnd, msgUp, 0, lp);
                    break;
                case "click":
                    PostMessage(hwnd, WM_MOUSEMOVE, 0, lp);
                    Thread.Sleep(15);
                    PostMessage(hwnd, msgDown, mk, lp);
                    Thread.Sleep(25);
                    PostMessage(hwnd, msgUp, 0, lp);
                    break;
                case "dblclick":
                    PostMessage(hwnd, WM_MOUSEMOVE, 0, lp);
                    Thread.Sleep(12);
                    PostMessage(hwnd, msgDown, mk, lp);
                    Thread.Sleep(18);
                    PostMessage(hwnd, msgUp, 0, lp);
                    Thread.Sleep(25);
                    PostMessage(hwnd, msgDown, mk, lp);
                    Thread.Sleep(18);
                    PostMessage(hwnd, msgUp, 0, lp);
                    break;
                case "wheel":
                    PostMessage(hwnd, WM_MOUSEWHEEL, (nint)(wheelDelta << 16), MakeLParam(screenPt.X, screenPt.Y));
                    break;
                case "mousedrag_rel":
                    // Simulate relative camera sweep purely inside window messages around center
                    if (GetClientRect(hwnd, out var cr))
                    {
                        int tx = Math.Clamp((cr.Right / 2) + dx, 2, Math.Max(4, cr.Right - 2));
                        int ty = Math.Clamp((cr.Bottom / 2) + dy, 2, Math.Max(4, cr.Bottom - 2));
                        PostMessage(hwnd, WM_MOUSEMOVE, MK_RBUTTON, MakeLParam(tx, ty));
                    }
                    break;
            }
            return;
        }

        // Foreground SendInput mode (moves desktop cursor & brings window to front when explicitly requested)
        if (!EnsureWindowInteractive(hwnd)) return;

        if (act == "mousedrag_rel" || act == "moverel")
        {
            var rel = new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion
                {
                    mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = MOUSEEVENTF_MOVE }
                }
            };
            SendInput(1, new[] { rel }, Marshal.SizeOf<INPUT>());
            return;
        }

        if (TryGetClientCoords(hwnd, normX, normY, out _, out _, out var pt))
        {
            SetCursorPos(pt.X, pt.Y);
            Thread.Sleep(5);
        }

        uint downFlag = btn switch
        {
            "right" => MOUSEEVENTF_RIGHTDOWN,
            "middle" => MOUSEEVENTF_MIDDLEDOWN,
            _ => MOUSEEVENTF_LEFTDOWN
        };
        uint upFlag = btn switch
        {
            "right" => MOUSEEVENTF_RIGHTUP,
            "middle" => MOUSEEVENTF_MIDDLEUP,
            _ => MOUSEEVENTF_LEFTUP
        };

        var inputs = new List<INPUT>();
        switch (act)
        {
            case "mousemove":
            case "move":
                inputs.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_MOVE } } });
                break;
            case "mousedown":
            case "down":
                inputs.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = downFlag } } });
                break;
            case "mouseup":
            case "up":
                inputs.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = upFlag } } });
                break;
            case "click":
                inputs.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = downFlag } } });
                inputs.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = upFlag } } });
                break;
            case "dblclick":
                inputs.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = downFlag } } });
                inputs.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = upFlag } } });
                inputs.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = downFlag } } });
                inputs.Add(new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = upFlag } } });
                break;
            case "wheel":
                inputs.Add(new INPUT
                {
                    type = INPUT_MOUSE,
                    U = new InputUnion
                    {
                        mi = new MOUSEINPUT { mouseData = unchecked((uint)wheelDelta), dwFlags = MOUSEEVENTF_WHEEL }
                    }
                });
                break;
        }

        if (inputs.Count > 0)
            SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    public static void SendKeyAction(nint hwnd, string keyName, string action, bool backgroundOnly = true)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return;
        if (!TryResolveVirtualKey(keyName, out ushort vk, out bool extended)) return;

        ushort scan = (ushort)MapVirtualKey(vk, 0);
        string act = (action ?? "keypress").Trim().ToLowerInvariant();

        if (backgroundOnly)
        {
            PostMessage(hwnd, WM_ACTIVATE, 1, 0);
            uint extBit = extended ? (1u << 24) : 0u;
            nint downLp = (nint)(1u | ((uint)scan << 16) | extBit);
            nint upLp = (nint)(1u | ((uint)scan << 16) | extBit | (1u << 30) | (1u << 31));

            if (act is "keydown" or "down" or "keypress" or "press")
                PostMessage(hwnd, WM_KEYDOWN, vk, downLp);
            if (act is "keypress" or "press")
                Thread.Sleep(30);
            if (act is "keyup" or "up" or "keypress" or "press")
                PostMessage(hwnd, WM_KEYUP, vk, upLp);
            return;
        }

        if (!EnsureWindowInteractive(hwnd)) return;
        uint baseFlags = (scan != 0 ? KEYEVENTF_SCANCODE : 0u) | (extended ? KEYEVENTF_EXTENDEDKEY : 0u);

        var inputs = new List<INPUT>();
        if (act is "keydown" or "down" or "keypress" or "press")
        {
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = baseFlags } }
            });
        }
        if (act is "keyup" or "up" or "keypress" or "press")
        {
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = baseFlags | KEYEVENTF_KEYUP } }
            });
        }

        if (inputs.Count > 0)
            SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    public static void SendText(nint hwnd, string text, bool openRobloxChat = false, bool pressEnter = true, bool backgroundOnly = true)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return;

        if (backgroundOnly)
        {
            PostMessage(hwnd, WM_ACTIVATE, 1, 0);
            if (openRobloxChat)
            {
                SendKeyAction(hwnd, "Slash", "keypress", backgroundOnly: true);
                Thread.Sleep(60);
            }
            if (!string.IsNullOrEmpty(text))
            {
                foreach (char ch in text)
                    PostMessage(hwnd, WM_CHAR, ch, 1);
            }
            if (pressEnter)
            {
                Thread.Sleep(30);
                SendKeyAction(hwnd, "Enter", "keypress", backgroundOnly: true);
            }
            return;
        }

        if (!EnsureWindowInteractive(hwnd)) return;

        if (openRobloxChat)
        {
            SendKeyAction(hwnd, "Slash", "keypress", backgroundOnly: false);
            Thread.Sleep(60);
        }

        if (!string.IsNullOrEmpty(text))
        {
            var inputs = new List<INPUT>(text.Length * 2);
            foreach (char ch in text)
            {
                inputs.Add(new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE } }
                });
                inputs.Add(new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } }
                });
            }
            SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
        }

        if (pressEnter)
        {
            Thread.Sleep(30);
            SendKeyAction(hwnd, "Enter", "keypress", backgroundOnly: false);
        }
    }

    public static void ReleaseMovementAndModifiers(nint hwnd)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return;
        foreach (string k in new[] { "W", "A", "S", "D", "Space", "Shift", "Control", "Alt" })
        {
            SendKeyAction(hwnd, k, "keyup", backgroundOnly: true);
            if (TryResolveVirtualKey(k, out ushort vk, out bool extended))
            {
                ushort scan = (ushort)MapVirtualKey(vk, 0);
                uint flags = (scan != 0 ? KEYEVENTF_SCANCODE : 0u) | (extended ? KEYEVENTF_EXTENDEDKEY : 0u) | KEYEVENTF_KEYUP;
                var inp = new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } }
                };
                SendInput(1, new[] { inp }, Marshal.SizeOf<INPUT>());
            }
        }
    }

    private static bool TryResolveVirtualKey(string key, out ushort vk, out bool extended)
    {
        vk = 0;
        extended = false;
        if (string.IsNullOrWhiteSpace(key)) return false;

        string k = key.Trim();
        string ku = k.ToUpperInvariant();
        if (ku.StartsWith("KEY") && ku.Length == 4) ku = ku[3..];
        if (ku.StartsWith("DIGIT") && ku.Length == 6) ku = ku[5..];

        if (ku.Length == 1)
        {
            char c = ku[0];
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
            {
                vk = c;
                return true;
            }
            if (c == '/') { vk = 0xBF; return true; }
            if (c == ' ') { vk = 0x20; return true; }
        }

        switch (ku)
        {
            case "SPACE": case " ": vk = 0x20; return true;
            case "ENTER": case "RETURN": vk = 0x0D; return true;
            case "ESC": case "ESCAPE": vk = 0x1B; return true;
            case "TAB": vk = 0x09; return true;
            case "BACKSPACE": vk = 0x08; return true;
            case "SHIFT": case "LSHIFT": case "SHIFTLEFT": vk = 0x10; return true;
            case "CONTROL": case "CTRL": case "CONTROLLEFT": vk = 0x11; return true;
            case "ALT": case "ALTLEFT": vk = 0x12; return true;
            case "SLASH": vk = 0xBF; return true;
            case "MINUS": vk = 0xBD; return true;
            case "EQUAL": case "EQUALS": vk = 0xBB; return true;
            case "ARROWUP": case "UP": vk = 0x26; extended = true; return true;
            case "ARROWDOWN": case "DOWN": vk = 0x28; extended = true; return true;
            case "ARROWLEFT": case "LEFT": vk = 0x25; extended = true; return true;
            case "ARROWRIGHT": case "RIGHT": vk = 0x27; extended = true; return true;
            case "DELETE": vk = 0x2E; extended = true; return true;
            case "HOME": vk = 0x24; extended = true; return true;
            case "END": vk = 0x23; extended = true; return true;
        }

        if (ku.StartsWith("F") && int.TryParse(ku[1..], out int fn) && fn >= 1 && fn <= 12)
        {
            vk = (ushort)(0x70 + (fn - 1));
            return true;
        }

        return false;
    }
}
