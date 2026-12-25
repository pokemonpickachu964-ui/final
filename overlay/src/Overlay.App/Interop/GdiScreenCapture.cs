using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.App.Interop;

/// <summary>
/// Captures the desktop with GDI (<c>BitBlt</c> into a 32-bit top-down DIB section) and writes
/// a PNG. Capture only: it reads pixels that are already on screen and never touches a game
/// process, its memory or its input queue.
/// </summary>
/// <remarks>
/// UNVERIFIED ON WINDOWS. Written against documented Win32/WPF APIs but this environment has
/// no .NET SDK and no desktop, so neither the capture, the multi-monitor offset handling nor
/// the per-monitor DPI behaviour has been executed. Treat the Windows checklist in
/// Documentation/PROJECT_STATUS.md as outstanding until it is run on a real machine.
/// </remarks>
public sealed class GdiScreenCapture : IScreenCaptureService
{
    private readonly ILogSink _log;

    public GdiScreenCapture(ILogSink log)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public IReadOnlyList<PhysicalRect> GetMonitors() => MonitorInterop.GetMonitorBounds(_log);

    public Task<ScreenCaptureOutcome> CaptureAsync(
        ScreenCaptureRequest request,
        string outputPngPath,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(ScreenCaptureOutcome.Failure(
                ScreenCaptureStatus.CaptureFailed,
                "Screen capture uses Win32 GDI and is only available on Windows."));
        }

        if (string.IsNullOrWhiteSpace(outputPngPath))
        {
            return Task.FromResult(ScreenCaptureOutcome.Failure(
                ScreenCaptureStatus.InvalidRequest, "No output path was provided for the captured frame."));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(ScreenCaptureOutcome.Cancelled());
        }

        var monitors = GetMonitors();

        if (!CaptureRegionResolver.TryResolve(request, monitors, out var resolved, out var resolveError))
        {
            _log.Warn("Screen capture request rejected.", resolveError);
            return Task.FromResult(ScreenCaptureOutcome.Failure(
                ScreenCaptureStatus.InvalidRequest, resolveError));
        }

        if (!CaptureRegionResolver.TryClipToDisplays(resolved, monitors, out var region))
        {
            return Task.FromResult(ScreenCaptureOutcome.Failure(
                ScreenCaptureStatus.InvalidRequest,
                $"The capture area {resolved} does not overlap any display."));
        }

        if (CaptureRegionResolver.IsDisplayLayoutChanged(resolved, region))
        {
            _log.Warn(
                "The display layout changed while resolving the capture area; using the clipped region.",
                $"{resolved} -> {region}");
        }

        // BitBlt and PNG encoding block, so they run off the UI thread.
        return Task.Run(
            () =>
            {
                try
                {
                    return CaptureBlocking(region, outputPngPath!, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    TryDelete(outputPngPath!);
                    return ScreenCaptureOutcome.Cancelled();
                }
                catch (Exception ex)
                {
                    _log.Error("Screen capture failed.", ex);
                    TryDelete(outputPngPath!);
                    return ScreenCaptureOutcome.Failure(ScreenCaptureStatus.CaptureFailed, ex.Message);
                }
            },
            CancellationToken.None);
    }

    private ScreenCaptureOutcome CaptureBlocking(
        PhysicalRect region,
        string outputPngPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var width = CoordinateMapper.ToPixelLength(region.Width);
        var height = CoordinateMapper.ToPixelLength(region.Height);

        if (width <= 0 || height <= 0)
        {
            return ScreenCaptureOutcome.Failure(
                ScreenCaptureStatus.InvalidRequest,
                $"The capture area rounds to {width}x{height} pixels.");
        }

        var screenContext = NativeMethods.GetDC(IntPtr.Zero);
        if (screenContext == IntPtr.Zero)
        {
            return ScreenCaptureOutcome.Failure(
                ScreenCaptureStatus.CaptureFailed,
                $"GetDC(NULL) failed ({MonitorInterop.DescribeLastError()}).");
        }

        IntPtr memoryContext = IntPtr.Zero;
        IntPtr bitmap = IntPtr.Zero;
        IntPtr previous = IntPtr.Zero;

        try
        {
            memoryContext = NativeMethods.CreateCompatibleDC(screenContext);
            if (memoryContext == IntPtr.Zero)
            {
                return ScreenCaptureOutcome.Failure(
                    ScreenCaptureStatus.CaptureFailed,
                    $"CreateCompatibleDC failed ({MonitorInterop.DescribeLastError()}).");
            }

            var info = new NativeMethods.BitmapInfo
            {
                Header = new NativeMethods.BitmapInfoHeader
                {
                    Size = Marshal.SizeOf<NativeMethods.BitmapInfoHeader>(),
                    Width = width,
                    // Negative height requests a top-down DIB, matching PNG row order.
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = NativeMethods.BiRgb,
                },
            };

            bitmap = NativeMethods.CreateDIBSection(
                memoryContext, ref info, NativeMethods.DibRgbColors, out var bits, IntPtr.Zero, 0);

            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
            {
                return ScreenCaptureOutcome.Failure(
                    ScreenCaptureStatus.CaptureFailed,
                    $"CreateDIBSection failed ({MonitorInterop.DescribeLastError()}).");
            }

            previous = NativeMethods.SelectObject(memoryContext, bitmap);

            if (!NativeMethods.BitBlt(
                    memoryContext,
                    0,
                    0,
                    width,
                    height,
                    screenContext,
                    CoordinateMapper.ToPixelLength(region.X),
                    CoordinateMapper.ToPixelLength(region.Y),
                    NativeMethods.Srccopy))
            {
                return ScreenCaptureOutcome.Failure(
                    ScreenCaptureStatus.CaptureFailed,
                    $"BitBlt failed ({MonitorInterop.DescribeLastError()}).");
            }

            cancellationToken.ThrowIfCancellationRequested();

            var stride = width * 4;
            var buffer = new byte[stride * height];
            Marshal.Copy(bits, buffer, 0, buffer.Length);

            var source = BitmapSource.Create(
                width, height, 96.0, 96.0, PixelFormats.Bgr32, null, buffer, stride);
            source.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));

            var directory = Path.GetDirectoryName(outputPngPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using (var stream = new FileStream(outputPngPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoder.Save(stream);
            }

            var size = new FileInfo(outputPngPath).Length;
            if (size <= 0)
            {
                TryDelete(outputPngPath);
                return ScreenCaptureOutcome.Failure(
                    ScreenCaptureStatus.CaptureFailed,
                    "The captured frame was written as an empty file.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            return ScreenCaptureOutcome.Captured(
                outputPngPath, region, width, height, DateTimeOffset.UtcNow);
        }
        finally
        {
            if (previous != IntPtr.Zero)
            {
                NativeMethods.SelectObject(memoryContext, previous);
            }

            if (bitmap != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(bitmap);
            }

            if (memoryContext != IntPtr.Zero)
            {
                NativeMethods.DeleteDC(memoryContext);
            }

            NativeMethods.ReleaseDC(IntPtr.Zero, screenContext);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Harmless.
        }
        catch (UnauthorizedAccessException)
        {
            // Harmless.
        }
    }
}
