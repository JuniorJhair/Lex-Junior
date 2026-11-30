using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LexBrowser.Core.Interop;

namespace LexBrowser.UI;

internal static class WindowScreenHelper
{
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    public static Rect GetWorkAreaForWindow(Window? window)
    {
        try
        {
            IntPtr hwnd = window != null ? new WindowInteropHelper(window).Handle : IntPtr.Zero;
            IntPtr monitor = hwnd != IntPtr.Zero
                ? NativeMethods.MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)
                : IntPtr.Zero;

            if (monitor == IntPtr.Zero && window != null &&
                !double.IsNaN(window.Left) && !double.IsNaN(window.Top))
            {
                var scale = GetDpiScale(window);
                double w = double.IsNaN(window.Width) || window.Width <= 0 ? 400 : window.Width;
                double h = double.IsNaN(window.Height) || window.Height <= 0 ? 300 : window.Height;
                var pt = new NativeMethods.POINT
                {
                    x = (int)Math.Round((window.Left + w * 0.5) * scale.X),
                    y = (int)Math.Round((window.Top + h * 0.5) * scale.Y)
                };
                monitor = NativeMethods.MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            }

            if (monitor != IntPtr.Zero)
            {
                return WorkAreaFromMonitor(monitor, window);
            }
        }
        catch { }

        return SystemParameters.WorkArea;
    }

    public static Rect GetWorkAreaForDipPoint(double dipX, double dipY, Visual? referenceVisual = null)
    {
        try
        {
            var scale = GetDpiScale(referenceVisual);
            var pt = new NativeMethods.POINT
            {
                x = (int)Math.Round(dipX * scale.X),
                y = (int)Math.Round(dipY * scale.Y)
            };
            IntPtr monitor = NativeMethods.MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                return WorkAreaFromMonitor(monitor, referenceVisual);
            }
        }
        catch { }

        return SystemParameters.WorkArea;
    }

    public static Rect GetWorkAreaForCursor(Visual? referenceVisual = null)
    {
        try
        {
            if (NativeMethods.GetCursorPos(out var pt))
            {
                IntPtr monitor = NativeMethods.MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    return WorkAreaFromMonitor(monitor, referenceVisual);
                }
            }
        }
        catch { }

        return SystemParameters.WorkArea;
    }

    public static (double X, double Y) GetDpiScale(Visual? visual)
    {
        try
        {
            if (visual != null)
            {
                var dpi = VisualTreeHelper.GetDpi(visual);
                if (dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0)
                {
                    return (dpi.DpiScaleX, dpi.DpiScaleY);
                }
            }
        }
        catch { }

        return (1.0, 1.0);
    }

    private static Rect WorkAreaFromMonitor(IntPtr hMonitor, Visual? referenceVisual)
    {
        var mi = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfo(hMonitor, ref mi))
        {
            return SystemParameters.WorkArea;
        }

        double scaleX = 1.0;
        double scaleY = 1.0;
        try
        {
            if (referenceVisual != null)
            {
                var source = PresentationSource.FromVisual(referenceVisual);
                if (source?.CompositionTarget != null)
                {
                    var m = source.CompositionTarget.TransformToDevice;
                    if (m.M11 > 0 && m.M22 > 0)
                    {
                        scaleX = m.M11;
                        scaleY = m.M22;
                    }
                }
                else
                {
                    (scaleX, scaleY) = GetDpiScale(referenceVisual);
                }
            }
        }
        catch { }

        double left = mi.rcWork.left / scaleX;
        double top = mi.rcWork.top / scaleY;
        double width = Math.Max(1.0, mi.rcWork.Width / scaleX);
        double height = Math.Max(1.0, mi.rcWork.Height / scaleY);
        return new Rect(left, top, width, height);
    }
}
