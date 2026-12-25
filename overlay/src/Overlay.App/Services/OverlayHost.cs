using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using OverlayAssistant.App.Interop;
using OverlayAssistant.App.Views;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Hotkeys;
using OverlayAssistant.Core.Selection;
using OverlayAssistant.Core.Settings;
using OverlayAssistant.Core.Cue;
using OverlayAssistant.Core.Events;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.App.Services;

/// <summary>
/// Owns the overlay lifetime and translates control-panel actions into window state. All the
/// decision logic that can be tested lives in Overlay.Core; this class only applies it.
/// </summary>
public sealed class OverlayHost : IDisposable
{
    private readonly ILogSink _log;
    private readonly OverlaySettingsStore _store;
    private HotkeyService? _hotkeys;
    private Win32HotkeyRegistrar? _registrar;
    private PhysicalRect _monitorBounds = PhysicalRect.Empty;
    private bool _messagesHooked;
    private bool _disposed;

    public OverlayHost(OverlaySettings settings, ILogSink log, OverlaySettingsStore store)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Overlay = new OverlayWindow(log);
        Overlay.DragFinished += OnDragFinished;
        Overlay.DisplayChanged += OnDisplayChanged;
    }

    public OverlayWindow Overlay { get; }

    public OverlaySettings Settings { get; private set; }

    public bool IsRunning { get; private set; }

    public bool IsOverlayVisible => Overlay.IsVisible;

    public event Action? StateChanged;

    /// <summary>Raised when a detection boundary is shown or cleared.</summary>
    public event Action? DetectionChanged;

    /// <summary>Raised when tracked balls are shown or cleared.</summary>
    public event Action? TrackingChanged;

    /// <summary>Raised when the cue ball or the cue stick is shown or cleared.</summary>
    public event Action? CueChanged;

    /// <summary>Raised when the manually placed ball positions are shown or cleared.</summary>
    public event Action? ManualPositionsChanged;

    public event Action? EventsChanged;

    public event Action? HotkeysChanged;

    public IReadOnlyList<HotkeyRegistrationResult> LastHotkeyResults { get; private set; } =
        Array.Empty<HotkeyRegistrationResult>();

    /// <summary>True while a detection boundary is drawn on the overlay.</summary>
    public bool HasDetection { get; private set; }

    /// <summary>True while tracked balls are drawn on the overlay.</summary>
    public bool HasTracking { get; private set; }

    /// <summary>True while a cue ball or a cue stick is drawn on the overlay.</summary>
    public bool HasCue { get; private set; }

    /// <summary>True while manual cue/target markers are drawn on the overlay.</summary>
    public bool HasManualPositions { get; private set; }

    /// <summary>True when the session-history panel has something to show.</summary>
    public bool HasEventPanel { get; private set; }

    /// <summary>Physical bounds the overlay currently covers, used to project detections.</summary>
    public PhysicalRect OverlayBounds => Overlay.PhysicalBounds;

    /// <summary>DPI scale of the monitor the overlay sits on.</summary>
    public double OverlayDpiScale => Overlay.DpiScale;

    /// <summary>Registers hotkeys on the given window and prepares the overlay placement.</summary>
    public void Initialize(IntPtr hotkeyWindowHandle)
    {
        _monitorBounds = WindowInterop.GetPrimaryMonitorBounds();
        _log.Info("Primary monitor bounds resolved.", _monitorBounds.ToString());

        if (hotkeyWindowHandle == IntPtr.Zero)
        {
            _log.Error("Hotkey registration skipped: the control panel window handle is not available.");
        }
        else
        {
            var source = HwndSource.FromHwnd(hotkeyWindowHandle);
            if (source is null)
            {
                _log.Error("Hotkey registration skipped: the control panel has no WPF message source.");
            }
            else
            {
                _registrar = new Win32HotkeyRegistrar(source, _log);
                _registrar.Pressed += OnHotkeyPressed;
                _hotkeys = new HotkeyService(_registrar, _log);
                ApplyHotkeys(Settings.ShowHideHotkey, Settings.StartStopHotkey);
            }
        }

        Overlay.ApplyState(Settings);

        if (Settings.ShowOnStartup)
        {
            StartOverlay();
        }
        else
        {
            _log.Info("Overlay not started: ShowOnStartup is disabled.");
        }

        StateChanged?.Invoke();
    }

    public void StartOverlay()
    {
        if (IsRunning)
        {
            return;
        }

        IsRunning = true;

        // Show first: the HWND does not exist until the window is shown, and placement and
        // message hooking both need it.
        Overlay.ApplyState(Settings);
        Overlay.Show();
        HookOverlayMessages();
        EnsurePlaced();
        _log.Info("Overlay started.");
        StateChanged?.Invoke();
    }

    public void StopOverlay()
    {
        if (!IsRunning)
        {
            return;
        }

        IsRunning = false;
        Overlay.Hide();
        _log.Info("Overlay stopped.");
        StateChanged?.Invoke();
    }

    public void ShowOverlay()
    {
        if (!IsRunning)
        {
            StartOverlay();
            return;
        }

        Overlay.Show();
        _log.Info("Overlay shown.");
        StateChanged?.Invoke();
    }

    public void HideOverlay()
    {
        if (!IsRunning)
        {
            return;
        }

        Overlay.Hide();
        _log.Info("Overlay hidden.");
        StateChanged?.Invoke();
    }

    public void ToggleVisibility()
    {
        if (IsRunning && Overlay.IsVisible)
        {
            HideOverlay();
        }
        else
        {
            ShowOverlay();
        }
    }

    public void ToggleRunning()
    {
        if (IsRunning)
        {
            StopOverlay();
        }
        else
        {
            StartOverlay();
        }
    }

    /// <summary>Nudges the overlay by a DIP amount and persists the resulting offset.</summary>
    public void Nudge(double deltaXDips, double deltaYDips)
    {
        if (!IsRunning)
        {
            StartOverlay();
        }

        Overlay.MoveBy(deltaXDips, deltaYDips);
        PersistOffsetFromOverlay();
        StateChanged?.Invoke();
    }

    public void ResetPosition()
    {
        Settings = Settings.Clone();
        Settings.OffsetX = 0;
        Settings.OffsetY = 0;
        Settings = Settings.Normalize();
        _store.Save(Settings);

        if (IsRunning)
        {
            EnsurePlaced();
        }

        _log.Info("Overlay position reset to the monitor origin.");
        StateChanged?.Invoke();
    }

    /// <summary>Applies a settings change, persists it and refreshes the overlay.</summary>
    public void UpdateSettings(Action<OverlaySettings> mutate)
    {
        if (mutate is null)
        {
            throw new ArgumentNullException(nameof(mutate));
        }

        var updated = Settings.Clone();
        mutate(updated);
        Settings = updated.Normalize();

        Overlay.ApplyState(Settings);

        if (IsRunning)
        {
            EnsurePlaced();
        }

        _store.Save(Settings);
        StateChanged?.Invoke();
    }

    public IReadOnlyList<HotkeyRegistrationResult> ApplyHotkeys(string showHide, string startStop)
    {
        var applied = Settings.Clone();
        applied.ShowHideHotkey = showHide;
        applied.StartStopHotkey = startStop;
        Settings = applied.Normalize();

        if (_hotkeys is null)
        {
            _log.Warn("Hotkeys cannot be applied: the registrar is not initialised.");
            var failed = new[]
            {
                HotkeyRegistrationResult.Failed(HotkeyAction.ToggleShowHide, null, "Hotkey registrar is not initialised."),
                HotkeyRegistrationResult.Failed(HotkeyAction.ToggleStartStop, null, "Hotkey registrar is not initialised."),
            };
            LastHotkeyResults = failed;
            HotkeysChanged?.Invoke();
            return failed;
        }

        LastHotkeyResults = _hotkeys.Apply(Settings.ToHotkeyBindings());
        _store.Save(Settings);
        HotkeysChanged?.Invoke();
        StateChanged?.Invoke();
        return LastHotkeyResults;
    }

    public string DescribeState()
    {
        var visible = IsRunning ? (Overlay.IsVisible ? "visible" : "hidden") : "stopped";
        var bounds = Overlay.PhysicalBounds.IsEmpty ? "not placed" : Overlay.PhysicalBounds.ToString();
        return string.Format(
            CultureInfo.InvariantCulture,
            "overlay: {0} | bounds: {1} | dpi: {2:0.##}x | topmost: {3} | click-through: {4} | locked: {5} | opacity: {6:0.00}",
            visible,
            bounds,
            Overlay.DpiScale,
            Settings.AlwaysOnTop ? "on" : "off",
            Settings.ClickThrough ? "on" : "off",
            Settings.PositionLocked ? "on" : "off",
            Settings.Opacity);
    }

    /// <summary>
    /// Shows a detection boundary that was already projected to overlay DIPs. The overlay is
    /// started if needed, because a detected table should be visible immediately.
    /// </summary>
    public void ShowDetection(IReadOnlyList<PhysicalPoint> overlayPoints, string caption)
    {
        if (overlayPoints is null || overlayPoints.Count != 4)
        {
            _log.Warn("Detection boundary rejected: it does not have four corners.");
            return;
        }

        if (!IsRunning)
        {
            StartOverlay();
        }

        Overlay.ShowDetection(overlayPoints, caption);
        HasDetection = true;
        DetectionChanged?.Invoke();
        StateChanged?.Invoke();
    }

    public void ClearDetection()
    {
        Overlay.ClearDetection();
        HasDetection = false;
        DetectionChanged?.Invoke();
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Shows tracked balls that were already projected to overlay DIPs. The overlay is started if
    /// needed so a live track is visible immediately.
    /// </summary>
    public void ShowTracking(
        IReadOnlyList<OverlayBall> balls,
        IReadOnlyList<PhysicalPoint> region,
        string caption)
    {
        if (balls is null || balls.Count == 0)
        {
            _log.Warn("Tracked balls rejected: nothing was tracked in this frame.");
            return;
        }

        if (!IsRunning)
        {
            StartOverlay();
        }

        Overlay.ShowTracking(balls, region, caption);
        HasTracking = true;
        TrackingChanged?.Invoke();
        StateChanged?.Invoke();
    }

    public void ClearTracking()
    {
        Overlay.ClearTracking();
        HasTracking = false;
        TrackingChanged?.Invoke();
        StateChanged?.Invoke();
    }

    /// <summary>Turns the per-ball id chips on or off; the tracks themselves are unchanged.</summary>
    public void SetTrackLabelsVisible(bool visible) => Overlay.SetTrackLabelsVisible(visible);

    /// <summary>
    /// Shows the cue ball and the visible cue stick, already projected to overlay DIPs. The
    /// overlay is started if needed so the answer is visible immediately.
    /// </summary>
    public void ShowCue(OverlayCue cue, string caption)
    {
        if (cue is null || (!cue.HasCueBall && !cue.HasStick))
        {
            _log.Warn("Cue rejected: nothing cue-like was found in this frame.");
            return;
        }

        if (!IsRunning)
        {
            StartOverlay();
        }

        Overlay.ShowCue(cue, caption);
        HasCue = true;
        CueChanged?.Invoke();
        StateChanged?.Invoke();
    }

    public void ClearCue()
    {
        Overlay.ClearCue();
        HasCue = false;
        CueChanged?.Invoke();
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Shows the manually placed cue-ball and target-ball markers, already projected to overlay
    /// DIPs. The overlay is started if needed so a click is visible immediately.
    /// </summary>
    public void ShowManualPositions(IReadOnlyList<OverlayManualBall> positions, string caption)
    {
        if (positions is null || positions.Count == 0)
        {
            _log.Warn("Manual positions rejected: nothing was placed.");
            return;
        }

        if (!IsRunning)
        {
            StartOverlay();
        }

        Overlay.ShowManualPositions(positions, caption);
        HasManualPositions = true;
        ManualPositionsChanged?.Invoke();
        StateChanged?.Invoke();
    }

    /// <summary>Turns the manual markers off again, for example when automatic detection takes over.</summary>
    public void ClearManualPositions()
    {
        Overlay.ClearManualPositions();
        HasManualPositions = false;
        ManualPositionsChanged?.Invoke();
        StateChanged?.Invoke();
    }

    /// <summary>Turns the cue text chips on or off; the drawn cue itself is unchanged.</summary>
    public void SetCueLabelsVisible(bool visible) => Overlay.SetCueLabelsVisible(visible);

    /// <summary>
    /// Shows the session-history panel: the newest event entries plus the current verdict. The
    /// overlay is started if needed, so a verdict is visible as soon as it exists.
    /// </summary>
    public void ShowEvents(IReadOnlyList<SessionEntry> entries, string caption)
    {
        if (entries is null)
        {
            throw new ArgumentNullException(nameof(entries));
        }

        if (!IsRunning)
        {
            StartOverlay();
        }

        Overlay.ShowEvents(entries, caption);
        HasEventPanel = Overlay.HasEventPanel;
        EventsChanged?.Invoke();
        StateChanged?.Invoke();
    }

    public void ClearEvents()
    {
        Overlay.ClearEvents();
        HasEventPanel = false;
        EventsChanged?.Invoke();
        StateChanged?.Invoke();
    }

    /// <summary>Turns the whole session-history panel on or off.</summary>
    public void SetEventPanelVisible(bool visible) => Overlay.SetEventPanelVisible(visible);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_registrar is not null)
        {
            _registrar.Pressed -= OnHotkeyPressed;
            _registrar.Dispose();
            _registrar = null;
        }

        _hotkeys = null;
    }

    private void HookOverlayMessages()
    {
        if (_messagesHooked || Overlay.Handle == IntPtr.Zero)
        {
            return;
        }

        Overlay.HookMessages(OverlayWndProc);
        _messagesHooked = true;
        _log.Info("Overlay window messages hooked (WM_DISPLAYCHANGE / WM_DPICHANGED).");
    }

    private void EnsurePlaced()
    {
        if (!WindowInterop.TryGetMonitorBounds(Overlay.Handle, out var bounds) || bounds.IsEmpty)
        {
            bounds = _monitorBounds.IsEmpty ? WindowInterop.GetPrimaryMonitorBounds() : _monitorBounds;
        }

        _monitorBounds = bounds;
        Overlay.PlaceOverMonitor(bounds, Settings.OffsetX, Settings.OffsetY);
    }

    private void PersistOffsetFromOverlay()
    {
        var bounds = Overlay.PhysicalBounds;
        if (bounds.IsEmpty || _monitorBounds.IsEmpty)
        {
            return;
        }

        var updated = Settings.Clone();
        updated.OffsetX = bounds.X - _monitorBounds.X;
        updated.OffsetY = bounds.Y - _monitorBounds.Y;
        Settings = updated.Normalize();
        _store.Save(Settings);
    }

    private void OnDragFinished(PhysicalRect bounds)
    {
        PersistOffsetFromOverlay();
        _log.Info("Overlay moved by drag.", bounds.ToString());
        StateChanged?.Invoke();
    }

    private void OnDisplayChanged()
    {
        _log.Info("Display/DPI change reported by the overlay window; recomputing placement.");
        ReapplyPlacement();
    }

    private void OnHotkeyPressed(HotkeyAction action)
    {
        Overlay.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (action == HotkeyAction.ToggleShowHide)
                {
                    ToggleVisibility();
                }
                else
                {
                    ToggleRunning();
                }
            }
            catch (Exception ex)
            {
                _log.Error($"Hotkey action {action} failed.", ex);
            }
        }));
    }

    private IntPtr OverlayWndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message is NativeMethods.WmDisplayChange or NativeMethods.WmDpiChanged)
        {
            _log.Info($"Windows reported a display change (message 0x{message:X4}).");
            ReapplyPlacement();
        }

        return IntPtr.Zero;
    }

    private void ReapplyPlacement()
    {
        try
        {
            if (IsRunning)
            {
                EnsurePlaced();
                Overlay.ApplyState(Settings);
            }

            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _log.Error("Failed to reapply overlay placement after a display change.", ex);
        }
    }
}
