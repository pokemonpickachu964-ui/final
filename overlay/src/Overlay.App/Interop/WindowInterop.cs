using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.App.Interop;

/// <summary>Thin, logged wrappers around the Win32 calls the overlay needs.</summary>
internal static class WindowInterop
{
    internal static IntPtr GetHandle(Window window) => new WindowInteropHelper(window).Handle;

    internal static int GetExtendedStyle(IntPtr handle) => IntPtr.Size == 8
        ? unchecked((int)NativeMethods.GetWindowLongPtr64(handle, NativeMethods.GwlExStyle).ToInt64())
        : NativeMethods.GetWindowLong32(handle, NativeMethods.GwlExStyle);

    /// <summary>
    /// SetWindowLong* returns the *previous* value, so success is detected through the last
    /// Win32 error after clearing it, not through the return value.
    /// </summary>
    internal static bool SetExtendedStyle(IntPtr handle, int style)
    {
        Marshal.SetLastPInvokeError(0);

        if (IntPtr.Size == 8)
        {
            NativeMethods.SetWindowLongPtr64(handle, NativeMethods.GwlExStyle, new IntPtr(style));
        }
        else
        {
            NativeMethods.SetWindowLong32(handle, NativeMethods.GwlExStyle, style);
        }

        return Marshal.GetLastWin32Error() == 0;
    }

    /// <summary>
    /// Makes the overlay hit-test transparent so clicks reach whatever is underneath. The
    /// control panel is a separate window and stays interactive.
    /// </summary>
    internal static bool ApplyClickThrough(IntPtr handle, bool clickThrough)
    {
        var style = GetExtendedStyle(handle);

        // A layered window is required for a per-pixel transparent WPF surface anyway.
        style |= NativeMethods.WsExLayered;
        style |= NativeMethods.WsExToolWindow;

        style = clickThrough
            ? style | NativeMethods.WsExTransparent | NativeMethods.WsExNoActivate
            : style & ~NativeMethods.WsExTransparent & ~NativeMethods.WsExNoActivate;

        return SetExtendedStyle(handle, style);
    }

    internal static bool ApplyTopmost(IntPtr handle, bool topmost)
    {
        var insertAfter = topmost ? NativeMethods.HwndTopmost : NativeMethods.HwndNotTopmost;
        return NativeMethods.SetWindowPos(
            handle,
            insertAfter,
            0,
            0,
            0,
            0,
            NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder);
    }

    /// <summary>Positions the overlay using physical pixels, which is what Win32 expects.</summary>
    internal static bool ApplyPlacement(IntPtr handle, PhysicalRect bounds, bool topmost)
    {
        var rounded = CoordinateMapper.RoundedToPixels(bounds);
        var insertAfter = topmost ? NativeMethods.HwndTopmost : NativeMethods.HwndNotTopmost;

        return NativeMethods.SetWindowPos(
            handle,
            insertAfter,
            (int)rounded.X,
            (int)rounded.Y,
            (int)rounded.Width,
            (int)rounded.Height,
            // No SWP_SHOWWINDOW: placing a stopped/hidden overlay must not re-show it.
            NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder);
    }

    internal static bool TryGetMonitorBounds(IntPtr handle, out PhysicalRect bounds)
    {
        bounds = PhysicalRect.Empty;

        var monitor = NativeMethods.MonitorFromWindow(handle, NativeMethods.MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        var info = new NativeMethods.MonitorInfo
        {
            Size = Marshal.SizeOf<NativeMethods.MonitorInfo>(),
        };

        if (!NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        bounds = new PhysicalRect(
            info.Monitor.Left,
            info.Monitor.Top,
            info.Monitor.Right - info.Monitor.Left,
            info.Monitor.Bottom - info.Monitor.Top);

        return true;
    }

    internal static PhysicalRect GetPrimaryMonitorBounds()
    {
        var monitor = NativeMethods.MonitorFromPoint(
            new NativeMethods.Point { X = 0, Y = 0 },
            NativeMethods.MonitorDefaultToPrimary);

        if (monitor == IntPtr.Zero)
        {
            return new PhysicalRect(0, 0, 1920, 1080);
        }

        var info = new NativeMethods.MonitorInfo
        {
            Size = Marshal.SizeOf<NativeMethods.MonitorInfo>(),
        };

        if (!NativeMethods.GetMonitorInfo(monitor, ref info))
        {
            return new PhysicalRect(0, 0, 1920, 1080);
        }

        return new PhysicalRect(
            info.Monitor.Left,
            info.Monitor.Top,
            info.Monitor.Right - info.Monitor.Left,
            info.Monitor.Bottom - info.Monitor.Top);
    }

    internal static bool TryGetCursorPosition(out PhysicalPoint position)
    {
        if (NativeMethods.GetCursorPos(out var point))
        {
            position = new PhysicalPoint(point.X, point.Y);
            return true;
        }

        position = PhysicalPoint.Zero;
        return false;
    }

    internal static string DescribeLastError() =>
        $"{Marshal.GetLastWin32Error()} ({new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message})";
}
