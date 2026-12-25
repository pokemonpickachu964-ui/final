using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.App.Interop;

/// <summary>
/// Enumerates the monitors of the virtual desktop in physical pixels, primary first.
/// </summary>
/// <remarks>
/// Unverified on Windows: this sandbox has no .NET toolchain and no desktop session, so the
/// enumeration, the primary-first ordering and the DPI-awareness behaviour are reviewed by
/// reading only. The app manifest declares per-monitor-v2 awareness, which is what makes
/// <c>GetMonitorInfo</c> report physical rather than scaled pixels.
/// </remarks>
internal static class MonitorInterop
{
    internal static IReadOnlyList<PhysicalRect> GetMonitorBounds(ILogSink? log = null)
    {
        var monitors = new List<(PhysicalRect Bounds, bool Primary)>();

        try
        {
            NativeMethods.MonitorEnumProc callback = (IntPtr monitor, IntPtr deviceContext, ref NativeMethods.Rect rect, IntPtr data) =>
            {
                var info = new NativeMethods.MonitorInfo { Size = Marshal.SizeOf<NativeMethods.MonitorInfo>() };

                if (NativeMethods.GetMonitorInfo(monitor, ref info))
                {
                    var bounds = new PhysicalRect(
                        info.Monitor.Left,
                        info.Monitor.Top,
                        info.Monitor.Right - info.Monitor.Left,
                        info.Monitor.Bottom - info.Monitor.Top);

                    monitors.Add((bounds, (info.Flags & NativeMethods.MonitorInfoPrimary) != 0));
                }
                else
                {
                    var fallback = new PhysicalRect(
                        rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
                    monitors.Add((fallback, false));
                }

                return true;
            };

            if (!NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero))
            {
                log?.Warn(
                    "Monitor enumeration failed; falling back to the primary monitor.",
                    DescribeLastError());
            }
        }
        catch (Exception ex)
        {
            log?.Error("Monitor enumeration threw; falling back to the primary monitor.", ex);
        }

        if (monitors.Count == 0)
        {
            var fallback = WindowInterop.GetPrimaryMonitorBounds();
            return fallback.IsEmpty ? Array.Empty<PhysicalRect>() : new[] { fallback };
        }

        // Primary first: CaptureRegionResolver treats index 0 as the primary monitor.
        return monitors
            .OrderByDescending(entry => entry.Primary)
            .Select(entry => entry.Bounds)
            .ToArray();
    }

    internal static string DescribeLastError()
    {
        var code = Marshal.GetLastWin32Error();
        return code == 0
            ? "no Win32 error was reported"
            : $"Win32 error {code}: {new System.ComponentModel.Win32Exception(code).Message}";
    }
}
