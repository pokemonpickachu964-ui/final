using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using OverlayAssistant.App.Interop;
using OverlayAssistant.Core.Cue;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Events;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Selection;
using OverlayAssistant.Core.Settings;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.App.Views;

/// <summary>
/// Borderless, transparent, always-on-top overlay that sits over the desktop. It draws the UI
/// test layer only; it never reads a game process, injects code or sends input.
/// </summary>
public partial class OverlayWindow : Window
{
    private readonly ILogSink _log;
    private bool _clickThrough = true;
    private bool _positionLocked;
    private bool _dragging;
    private PhysicalPoint _dragStartCursor = PhysicalPoint.Zero;
    private PhysicalRect _dragStartBounds = PhysicalRect.Empty;
    private bool _showTrackLabels = true;
    private bool _showCueLabels = true;
    private bool _showEventPanel = true;

    public OverlayWindow(ILogSink log)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        InitializeComponent();

        Loaded += (_, _) => RefreshSurface();
        SizeChanged += (_, _) => RefreshSurface();
    }

    /// <summary>Raised after a drag ends so the host can persist the new offset.</summary>
    public event Action<PhysicalRect>? DragFinished;

    /// <summary>Raised when the DPI or display layout changed and placement must be recomputed.</summary>
    public event Action? DisplayChanged;

    public IntPtr Handle { get; private set; }

    public double DpiScale { get; private set; } = 1.0;

    public PhysicalRect PhysicalBounds { get; private set; } = PhysicalRect.Empty;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        Handle = WindowInterop.GetHandle(this);
        DpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;

        if (Handle == IntPtr.Zero)
        {
            _log.Error("Overlay window handle was null after source initialisation; the overlay cannot be positioned.");
            return;
        }

        _log.Info(
            "Overlay window created.",
            $"hwnd=0x{Handle.ToInt64():X} dpiScale={DpiScale:0.##}");

        if (!WindowInterop.ApplyClickThrough(Handle, _clickThrough))
        {
            _log.Warn("Could not apply the click-through window style at startup.", WindowInterop.DescribeLastError());
        }
    }

    public void HookMessages(HwndSourceHook hook)
    {
        if (Handle == IntPtr.Zero)
        {
            _log.Warn("Window message hook skipped: no window handle yet.");
            return;
        }

        HwndSource.FromHwnd(Handle)?.AddHook(hook);
    }

    /// <summary>Applies every user-visible setting to the live window.</summary>
    public void ApplyState(OverlaySettings settings)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        Opacity = settings.Opacity;
        Topmost = settings.AlwaysOnTop;
        _clickThrough = settings.ClickThrough;
        _positionLocked = settings.PositionLocked;

        if (Handle == IntPtr.Zero)
        {
            return;
        }

        if (!WindowInterop.ApplyClickThrough(Handle, _clickThrough))
        {
            _log.Warn(
                $"Could not {(settings.ClickThrough ? "enable" : "disable")} click-through.",
                WindowInterop.DescribeLastError());
        }

        if (!WindowInterop.ApplyTopmost(Handle, settings.AlwaysOnTop))
        {
            _log.Warn("Could not apply the always-on-top state.", WindowInterop.DescribeLastError());
        }
    }

    /// <summary>Cover the monitor (or the primary monitor) using physical-pixel placement.</summary>
    public void PlaceOverMonitor(PhysicalRect monitorBounds, double offsetX, double offsetY)
    {
        if (Handle == IntPtr.Zero)
        {
            return;
        }

        var shifted = monitorBounds.Offset(offsetX, offsetY);
        var placement = CoordinateMapper.ComputePlacement(shifted, DpiScale);

        Width = placement.DipWidth;
        Height = placement.DipHeight;

        if (!WindowInterop.ApplyPlacement(Handle, placement.PhysicalBounds, Topmost))
        {
            _log.Warn("SetWindowPos failed while placing the overlay.", WindowInterop.DescribeLastError());
            return;
        }

        PhysicalBounds = placement.PhysicalBounds;
        RefreshSurface();
    }

    public void MoveBy(double deltaXdips, double deltaYdips)
    {
        if (Handle == IntPtr.Zero || PhysicalBounds.IsEmpty)
        {
            return;
        }

        var deltaX = CoordinateMapper.DipsToPixels(deltaXdips, DpiScale);
        var deltaY = CoordinateMapper.DipsToPixels(deltaYdips, DpiScale);

        if (WindowInterop.TryGetMonitorBounds(Handle, out var monitor))
        {
            var candidate = CoordinateMapper.ClampInside(
                PhysicalBounds.Offset(deltaX, deltaY),
                monitor,
                CoordinateMapper.DefaultMinVisibleDips,
                DpiScale);

            if (WindowInterop.ApplyPlacement(Handle, candidate, Topmost))
            {
                PhysicalBounds = candidate;
                RefreshSurface();
                DragFinished?.Invoke(PhysicalBounds);
            }
        }
    }

    /// <summary>
    /// Shows a detected boundary. The calibration test layer is hidden first so detection output
    /// and calibration visuals are never on screen together.
    /// </summary>
    public void ShowDetection(IReadOnlyList<PhysicalPoint> overlayPoints, string caption)
    {
        if (overlayPoints is null || overlayPoints.Count != 4)
        {
            _log.Warn("A detection boundary needs four projected corners; nothing was drawn.");
            return;
        }

        DetectionLayer.Show(overlayPoints, caption, DpiScale);
        UpdateCalibrationVisibility();
        _log.Info("Detection boundary drawn.", caption);
    }

    /// <summary>Removes the detection boundary; the test layer returns only if nothing else is shown.</summary>
    public void ClearDetection()
    {
        DetectionLayer.Clear();
        UpdateCalibrationVisibility();
    }

    /// <summary>
    /// Shows tracked balls and the playable region they were restricted to. An empty list is
    /// refused rather than drawn, so a failed detection cannot look like a confirmed ball.
    /// </summary>
    public void ShowTracking(
        IReadOnlyList<OverlayBall> balls,
        IReadOnlyList<PhysicalPoint> region,
        string caption)
    {
        if (balls is null || balls.Count == 0)
        {
            _log.Warn("Ball tracking draw requested without any ball; nothing was drawn.");
            return;
        }

        TrackingLayer.Show(balls, region, caption, _showTrackLabels, DpiScale);
        UpdateCalibrationVisibility();
        _log.Info("Tracked balls drawn.", caption);
    }

    /// <summary>Removes the tracked balls; the test layer returns only if nothing else is shown.</summary>
    public void ClearTracking()
    {
        TrackingLayer.Clear();
        UpdateCalibrationVisibility();
    }

    /// <summary>Turns the per-ball id chips on or off.</summary>
    public void SetTrackLabelsVisible(bool visible)
    {
        _showTrackLabels = visible;
        TrackingLayer.SetLabelsVisible(visible);
    }

    /// <summary>
    /// Shows the cue-ball and target-ball positions a person placed by clicking. An empty list is
    /// refused rather than drawn, so switching the source to automatic leaves nothing stale behind.
    /// </summary>
    public void ShowManualPositions(IReadOnlyList<OverlayManualBall> positions, string caption)
    {
        if (positions is null || positions.Count == 0)
        {
            _log.Warn("Manual positions draw requested without a position; nothing was drawn.");
            return;
        }

        ManualLayer.Show(positions, caption, DpiScale);
        UpdateCalibrationVisibility();
        _log.Info("Manual ball positions drawn.", caption);
    }

    /// <summary>Removes the manual markers; the test layer returns only if nothing else is shown.</summary>
    public void ClearManualPositions()
    {
        ManualLayer.Clear();
        UpdateCalibrationVisibility();
    }

    /// <summary>
    /// Shows the cue ball and the visible cue stick. A cue with neither part is refused rather
    /// than drawn, so a failed frame cannot look like a confirmed cue.
    /// </summary>
    public void ShowCue(OverlayCue cue, string caption)
    {
        if (cue is null)
        {
            _log.Warn("Cue draw requested without a cue; nothing was drawn.");
            return;
        }

        if (!cue.HasCueBall && !cue.HasStick)
        {
            _log.Warn("Cue draw requested without a cue ball or a stick; nothing was drawn.");
            return;
        }

        CueLayer.Show(cue, _showCueLabels, DpiScale);
        UpdateCalibrationVisibility();
        _log.Info("Cue drawn.", caption);
    }

    /// <summary>Removes the cue markings; the test layer returns only if nothing else is shown.</summary>
    public void ClearCue()
    {
        CueLayer.Clear();
        UpdateCalibrationVisibility();
    }

    /// <summary>Turns the cue text chips on or off.</summary>
    public void SetCueLabelsVisible(bool visible)
    {
        _showCueLabels = visible;
        CueLayer.SetLabelsVisible(visible);
    }

    /// <summary>
    /// Shows the session-history panel (text only, top-right). A caption is drawn even when the
    /// history is empty, so "nothing has been analysed" is visible instead of being blank.
    /// </summary>
    public void ShowEvents(IReadOnlyList<SessionEntry> entries, string caption)
    {
        if (entries is null)
        {
            throw new ArgumentNullException(nameof(entries));
        }

        if (!_showEventPanel)
        {
            return;
        }

        EventLayer.Show(entries, caption, DpiScale);
        UpdateCalibrationVisibility();
        _log.Info("Session history drawn.", $"{entries.Count} entry/entries: {caption}");
    }

    /// <summary>Removes the session-history panel.</summary>
    public void ClearEvents()
    {
        EventLayer.Clear();
        UpdateCalibrationVisibility();
    }

    /// <summary>Turns the whole session-history panel on or off.</summary>
    public void SetEventPanelVisible(bool visible)
    {
        _showEventPanel = visible;
        if (!visible)
        {
            EventLayer.Clear();
        }

        UpdateCalibrationVisibility();
    }

    public bool HasEventPanel => _showEventPanel && EventLayer.HasEntries;

    public bool HasDetectionBoundary => DetectionLayer.HasBoundary;

    public bool HasTrackedBalls => TrackingLayer.HasBalls;

    public bool HasCue => CueLayer.HasCue;

    public bool HasManualPositions => ManualLayer.HasPositions;

    /// <summary>
    /// The calibration test layer is a UI fixture, so it is visible only when neither detection nor
    /// tracking output is on screen - debug visuals never mix with real results.
    /// </summary>
    private void UpdateCalibrationVisibility()
    {
        var hideFixture = DetectionLayer.HasBoundary || TrackingLayer.HasBalls || CueLayer.HasCue ||
                          ManualLayer.HasPositions || EventLayer.HasEntries;
        Surface.Visibility = hideFixture ? Visibility.Collapsed : Visibility.Visible;

        if (!hideFixture)
        {
            Surface.Refresh(DpiScale);
        }
    }

    public void RefreshSurface()
    {
        DpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Surface.Refresh(DpiScale);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        DpiScale = newDpi.DpiScaleX;
        _log.Info(
            "Overlay DPI changed.",
            $"scale {oldDpi.DpiScaleX:0.##} -> {newDpi.DpiScaleX:0.##}");

        RefreshSurface();
        DisplayChanged?.Invoke();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        // A click-through or locked overlay must never start a drag.
        if (_clickThrough || _positionLocked || Handle == IntPtr.Zero)
        {
            return;
        }

        if (!WindowInterop.TryGetCursorPosition(out var cursor))
        {
            _log.Warn("Could not read the cursor position; drag not started.");
            return;
        }

        _dragging = true;
        _dragStartCursor = cursor;
        _dragStartBounds = PhysicalBounds;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (!_dragging)
        {
            return;
        }

        if (!WindowInterop.TryGetCursorPosition(out var cursor))
        {
            return;
        }

        var candidate = _dragStartBounds.Offset(
            cursor.X - _dragStartCursor.X,
            cursor.Y - _dragStartCursor.Y);

        var monitor = WindowInterop.TryGetMonitorBounds(Handle, out var bounds)
            ? bounds
            : CoordinateMapper.ComputePlacement(_dragStartBounds, DpiScale).PhysicalBounds;

        var clamped = CoordinateMapper.ClampInside(
            candidate,
            monitor,
            CoordinateMapper.DefaultMinVisibleDips,
            DpiScale);

        if (WindowInterop.ApplyPlacement(Handle, clamped, Topmost))
        {
            PhysicalBounds = clamped;
            RefreshSurface();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        ReleaseMouseCapture();
        DragFinished?.Invoke(PhysicalBounds);
    }
}
