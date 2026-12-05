using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using RobloxFleetManager.Native;

namespace RobloxFleetManager.Controls;

/// <summary>
/// Renders a hardware-scaled live DWM Thumbnail of a full-size (e.g. 960x540) Roblox window
/// directly inside this WPF tile slot without SetParent or shrinking the source SwapChain.
/// Shows the exact full-size game picture scaled neatly to fit the miniature viewport.
/// </summary>
public sealed class EmbeddedRobloxHost : Border
{
    private nint _sourceHwnd;
    private nint _destTopLevelHwnd;
    private nint _thumbId;
    private FrameworkElement? _clipContainer;
    private bool _suppressed;

    public nint AttachedChildHwnd => _sourceHwnd;

    public EmbeddedRobloxHost()
    {
        Background = Brushes.Black;
        Unloaded += (_, _) => UnregisterThumb();
        SizeChanged += (_, _) => UpdateThumbnailRect();
        IsVisibleChanged += (_, _) => UpdateThumbnailRect();
    }

    public void SetClipContainer(FrameworkElement? clipContainer)
    {
        _clipContainer = clipContainer;
        UpdateThumbnailRect();
    }

    public void SetSuppressed(bool suppressed)
    {
        _suppressed = suppressed;
        UpdateThumbnailRect();
    }

    public void AttachRobloxWindow(nint robloxHwnd)
    {
        if (_sourceHwnd == robloxHwnd && _thumbId != 0)
        {
            UpdateThumbnailRect();
            return;
        }

        UnregisterThumb();
        _sourceHwnd = robloxHwnd;

        if (_sourceHwnd == 0 || !Win32Interop.IsWindow(_sourceHwnd))
            return;

        EnsureRegistered();
        UpdateThumbnailRect();
    }

    public void DetachToParking()
    {
        UnregisterThumb();
        _sourceHwnd = 0;
    }

    private void EnsureRegistered()
    {
        if (_thumbId != 0 || _sourceHwnd == 0) return;
        var win = Window.GetWindow(this) ?? Application.Current?.MainWindow;
        if (win == null) return;
        nint destHwnd = new WindowInteropHelper(win).Handle;
        if (destHwnd == 0) return;

        _destTopLevelHwnd = destHwnd;
        int hr = Win32Interop.DwmRegisterThumbnail(destHwnd, _sourceHwnd, out nint tid);
        if (hr == 0 && tid != 0)
            _thumbId = tid;
    }

    public void UnregisterThumb()
    {
        if (_thumbId != 0)
        {
            Win32Interop.DwmUnregisterThumbnail(_thumbId);
            _thumbId = 0;
        }
    }

    public void UpdateThumbnailRect()
    {
        if (_sourceHwnd == 0 || !Win32Interop.IsWindow(_sourceHwnd))
        {
            UnregisterThumb();
            return;
        }

        if (_thumbId == 0)
            EnsureRegistered();

        if (_thumbId == 0) return;

        var win = Window.GetWindow(this) ?? Application.Current?.MainWindow;
        if (win == null || !IsVisible || _suppressed || ActualWidth < 4 || ActualHeight < 4 || win.WindowState == WindowState.Minimized)
        {
            HideThumbnail();
            return;
        }

        var source = PresentationSource.FromVisual(win);
        if (source?.CompositionTarget == null)
        {
            HideThumbnail();
            return;
        }

        try
        {
            var m = source.CompositionTarget.TransformToDevice;
            double dpiX = m.M11;
            double dpiY = m.M22;

            Point topLeft = TransformToAncestor(win).Transform(new Point(0, 0));
            double right = topLeft.X + ActualWidth;
            double bottom = topLeft.Y + ActualHeight;
            double left = topLeft.X;
            double top = topLeft.Y;

            // Clip cleanly against ScrollViewer viewport so scrolled cards never overlap topbar/headers
            if (_clipContainer != null && _clipContainer.IsVisible)
            {
                Point clipTl = _clipContainer.TransformToAncestor(win).Transform(new Point(0, 0));
                double clipR = clipTl.X + _clipContainer.ActualWidth;
                double clipB = clipTl.Y + _clipContainer.ActualHeight;

                left = Math.Max(left, clipTl.X);
                top = Math.Max(top, clipTl.Y);
                right = Math.Min(right, clipR);
                bottom = Math.Min(bottom, clipB);
            }

            if (right - left < 8 || bottom - top < 8)
            {
                HideThumbnail();
                return;
            }

            var props = new Win32Interop.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = Win32Interop.DWM_TNP_RECTDESTINATION | Win32Interop.DWM_TNP_VISIBLE | Win32Interop.DWM_TNP_SOURCECLIENTAREAONLY | Win32Interop.DWM_TNP_OPACITY,
                rcDestination = new Win32Interop.RECT
                {
                    Left = (int)Math.Round(left * dpiX),
                    Top = (int)Math.Round(top * dpiY),
                    Right = (int)Math.Round(right * dpiX),
                    Bottom = (int)Math.Round(bottom * dpiY)
                },
                opacity = 255,
                fVisible = true,
                fSourceClientAreaOnly = true
            };
            Win32Interop.DwmUpdateThumbnailProperties(_thumbId, ref props);
        }
        catch
        {
            HideThumbnail();
        }
    }

    private void HideThumbnail()
    {
        if (_thumbId == 0) return;
        var props = new Win32Interop.DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = Win32Interop.DWM_TNP_VISIBLE,
            fVisible = false
        };
        Win32Interop.DwmUpdateThumbnailProperties(_thumbId, ref props);
    }
}
