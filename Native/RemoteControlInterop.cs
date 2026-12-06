using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RobloxFleetManager.Native;

/// <summary>
/// Captures offscreen/onscreen Roblox client viewports as JPEG and dispatches real Win32 mouse,
/// relative camera drag, scan-code keyboard, and Unicode text input for remote browser/mobile play.
/// </summary>
public static class RemoteControlInterop
{
    private const uint PW_CLIENTONLY = 0x00000001;
    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const uint SRCCOPY = 0x00CC0020;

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

    public static byte[]? CaptureWindowJpeg(nint hwnd, int maxWidth = 960, int quality = 72)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd) || Win32Interop.IsIconic(hwnd))
            return null;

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

            // Deselect before handing HBITMAP to WIC/WPF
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

            var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 25, 95) };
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
                int w = Math.Max(800, Math.Min(1120, (work.Right - work.Left) - 80));
                int h = Math.Max(500, Math.Min(680, (work.Bottom - work.Top) - 80));
                int x = work.Left + Math.Max(20, ((work.Right - work.Left) - w) / 2);
                int y = work.Top + Math.Max(20, ((work.Bottom - work.Top) - h) / 2);
                Win32Interop.RestoreAppWindow(hwnd, x, y, w, h, keepIfAlreadyOnScreen: false);
            }
        }

        if (GetForegroundWindow() != hwnd)
        {
            Win32Interop.BringWindowToFront(hwnd);
            Thread.Sleep(25);
        }

        return true;
    }

    private static bool TryGetClientPoint(nint hwnd, double normX, double normY, out POINT screenPt)
    {
        screenPt = default;
        if (!GetClientRect(hwnd, out var rc)) return false;
        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        if (w <= 0 || h <= 0) return false;

        screenPt.X = (int)Math.Round(Math.Clamp(normX, 0.0, 1.0) * (w - 1));
        screenPt.Y = (int)Math.Round(Math.Clamp(normY, 0.0, 1.0) * (h - 1));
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
        int wheelDelta = 0)
    {
        if (!EnsureWindowInteractive(hwnd)) return;

        string act = (action ?? "").Trim().ToLowerInvariant();
        string btn = (button ?? "left").Trim().ToLowerInvariant();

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

        if (TryGetClientPoint(hwnd, normX, normY, out var pt))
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

    public static void SendKeyAction(nint hwnd, string keyName, string action)
    {
        if (!EnsureWindowInteractive(hwnd)) return;
        if (!TryResolveVirtualKey(keyName, out ushort vk, out bool extended)) return;

        ushort scan = (ushort)MapVirtualKey(vk, 0);
        uint baseFlags = (scan != 0 ? KEYEVENTF_SCANCODE : 0u) | (extended ? KEYEVENTF_EXTENDEDKEY : 0u);
        string act = (action ?? "keypress").Trim().ToLowerInvariant();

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

    public static void SendText(nint hwnd, string text, bool openRobloxChat = false, bool pressEnter = true)
    {
        if (!EnsureWindowInteractive(hwnd)) return;

        if (openRobloxChat)
        {
            SendKeyAction(hwnd, "Slash", "keypress");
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
            SendKeyAction(hwnd, "Enter", "keypress");
        }
    }

    public static void ReleaseMovementAndModifiers(nint hwnd)
    {
        if (hwnd == 0 || !Win32Interop.IsWindow(hwnd)) return;
        foreach (string k in new[] { "W", "A", "S", "D", "Space", "Shift", "Control", "Alt" })
        {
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
