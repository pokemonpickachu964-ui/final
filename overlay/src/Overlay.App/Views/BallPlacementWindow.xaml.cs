using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OverlayAssistant.App.Services;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Selection;

namespace OverlayAssistant.App.Views;

/// <summary>
/// Shows one captured frame of the table and turns clicks on it into manual ball positions.
/// </summary>
/// <remarks>
/// <para>
/// The window owns no geometry of its own: the click-to-frame and frame-to-overlay maths lives in
/// <see cref="PlacementCoordinateMapper"/> (Overlay.Core), so it is unit-testable without a desktop,
/// and the positions live in the shared <see cref="BallPositionSet"/>. This class only lays the
/// image out, translates a click and reports that something changed.
/// </para>
/// <para>
/// The image is letterboxed: the frame is scaled by one factor on both axes and centred, so the
/// same table point maps to the same frame pixel at any window size. A click in the empty band is
/// refused rather than clamped, because it is not on the table.
/// </para>
/// </remarks>
public partial class BallPlacementWindow : Window
{
    private readonly BallPlacementService _service;
    private readonly BallPositionSet _positions;
    private readonly ILogSink _log;
    private ImageFit _fit;
    private int _frameWidth;
    private int _frameHeight;
    private PhysicalRect _captureBounds = PhysicalRect.Empty;
    private bool _busy;

    // Starts suppressed so the Checked event raised by CueRadio during InitializeComponent cannot
    // touch controls that have not been created yet.
    private bool _suppressRoleEvents = true;

    public BallPlacementWindow(
        BallPlacementService service,
        BallPositionSet positions,
        ILogSink log)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _positions = positions ?? throw new ArgumentNullException(nameof(positions));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        InitializeComponent();

        _suppressRoleEvents = false;

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    /// <summary>Raised after a click or a clear changed the positions the application is using.</summary>
    public event Action? PositionsChanged;

    /// <summary>The role a click will place: whatever the radio buttons say.</summary>
    private BallRole SelectedRole =>
        TargetRadio.IsChecked == true ? BallRole.Target : BallRole.Cue;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await CaptureFrameAsync().ConfigureAwait(true);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        // The picture is a desktop screenshot and is only needed while the window is open. The
        // positions stay in force: each one carries the geometry it was clicked on.
        var removed = _service.ClearFrames();

        if (removed > 0)
        {
            _log.Info($"Placement frames removed on close: {removed}.");
        }
    }

    /// <summary>Captures a frame and displays it. Never runs concurrently with itself.</summary>
    private async Task<bool> CaptureFrameAsync()
    {
        if (_busy)
        {
            return false;
        }

        _busy = true;
        RecaptureButton.IsEnabled = false;
        PlacementStatusText.Text = "Capturing one frame of the primary monitor...";

        try
        {
            var outcome = await _service
                .CaptureAsync(CancellationToken.None)
                .ConfigureAwait(true);

            if (!outcome.HasFrame)
            {
                // No picture means no table to click on, so nothing is displayed and nothing is
                // placed; the text says which failure it was.
                PlacementStatusText.Text = $"Capture failed: {outcome.Describe()}";
                return false;
            }

            ApplyFrame(outcome);
            return true;
        }
        catch (Exception ex)
        {
            PlacementStatusText.Text = $"Capture failed: {ex.Message}";
            return false;
        }
        finally
        {
            _busy = false;
            RecaptureButton.IsEnabled = true;
        }
    }

    private void ApplyFrame(ScreenCaptureOutcome outcome)
    {
        // A click belongs to the frame it was made on, so a new frame invalidates the old positions
        // instead of drawing them over a different picture.
        var dropped = _positions.ClearAll();

        _frameWidth = outcome.PixelWidth;
        _frameHeight = outcome.PixelHeight;
        _captureBounds = outcome.CapturedBounds;

        FrameImage.Source = LoadFrameImage(outcome.FramePath!);
        Relayout();

        UpdateStatus(
            dropped > 0
                ? "A new frame was captured, so the previous click positions were dropped."
                : string.Empty);

        _log.Info("Placement frame captured.", outcome.Describe());
        RaisePositionsChanged();
    }

    /// <summary>Reads the PNG fully into memory so the file can be deleted while it is on screen.</summary>
    private static BitmapImage LoadFrameImage(string path)
    {
        var image = new BitmapImage();

        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
        image.UriSource = new Uri(path, UriKind.Absolute);
        image.EndInit();
        image.Freeze();

        return image;
    }

    /// <summary>Fits the frame into the panel and positions the image and the marker layer.</summary>
    private void Relayout()
    {
        if (_frameWidth <= 0 || _frameHeight <= 0)
        {
            return;
        }

        if (!PlacementCoordinateMapper.TryComputeFit(
                _frameWidth,
                _frameHeight,
                ImageCanvas.ActualWidth,
                ImageCanvas.ActualHeight,
                out _fit,
                out _))
        {
            // The panel has not been measured yet; SizeChanged calls this again once it has.
            PinLayer.Clear();
            return;
        }

        FrameHost.Width = _fit.DisplayWidth;
        FrameHost.Height = _fit.DisplayHeight;
        Canvas.SetLeft(FrameHost, _fit.OffsetX);
        Canvas.SetTop(FrameHost, _fit.OffsetY);

        RefreshPins();
    }

    /// <summary>Draws the stored positions in the displayed image's coordinate space.</summary>
    private void RefreshPins()
    {
        if (_frameWidth <= 0 || !_fit.IsUsable)
        {
            PinLayer.Clear();
            return;
        }

        var drawable = new List<OverlayManualBall>(2);

        foreach (var position in _positions.StoredPositions)
        {
            // Never draw a click over a frame it was not made on.
            if (position.FramePixelWidth != _frameWidth ||
                position.FramePixelHeight != _frameHeight)
            {
                continue;
            }

            drawable.Add(new OverlayManualBall(
                position,
                new PhysicalPoint(
                    position.FramePoint.X * _fit.Scale,
                    position.FramePoint.Y * _fit.Scale),
                PlacementCoordinateMapper.MarkerRadiusDips));
        }

        PinLayer.Show(
            drawable,
            "marked by click - manual, not detected",
            VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    private void PlaceAt(Point panelPoint)
    {
        if (_frameWidth <= 0 || _frameHeight <= 0)
        {
            PlacementStatusText.Text = "There is no table image yet, so nothing was placed. Capture a frame first.";
            return;
        }

        if (!PlacementCoordinateMapper.TryMapPanelPointToFrame(
                new PhysicalPoint(panelPoint.X, panelPoint.Y),
                _fit,
                _frameWidth,
                _frameHeight,
                out var framePoint,
                out var error))
        {
            PlacementStatusText.Text = error;
            return;
        }

        var role = SelectedRole;
        var moved = _positions.Has(role);

        // Placing the same role again replaces (moves) it; the set holds one position per role.
        _positions.Place(new ManualBallPosition(
            role,
            framePoint,
            _frameWidth,
            _frameHeight,
            _captureBounds,
            DateTimeOffset.UtcNow));

        if (_positions.Mode != BallPositionMode.Manual)
        {
            // A click is an explicit request for manual positions, so the mode follows it.
            _positions.SetMode(BallPositionMode.Manual);
        }

        RefreshPins();
        UpdateStatus(string.Format(
            CultureInfo.InvariantCulture,
            "{0} {1} at frame ({2:0.##}, {3:0.##}).",
            BallRoleText.Describe(role),
            moved ? "moved" : "placed",
            framePoint.X,
            framePoint.Y));
        RaisePositionsChanged();
    }

    private void UpdateStatus(string note)
    {
        var builder = new StringBuilder(_positions.Describe());

        builder.Append(Environment.NewLine);
        builder.Append(string.Format(
            CultureInfo.InvariantCulture,
            "frame: {0}x{1} from {2} | mode: {3}",
            _frameWidth,
            _frameHeight,
            _captureBounds.IsEmpty ? "not captured" : _captureBounds.ToString(),
            BallRoleText.DescribeMode(_positions.Mode)));

        if (note.Length > 0)
        {
            builder.Append(Environment.NewLine);
            builder.Append(note);
        }

        PlacementStatusText.Text = builder.ToString();
    }

    private void RaisePositionsChanged() => PositionsChanged?.Invoke();

    private void Host_SizeChanged(object sender, SizeChangedEventArgs e) => Relayout();

    private void ImageCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        PlaceAt(e.GetPosition(ImageCanvas));
        e.Handled = true;
    }

    private void ImageCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var role = SelectedRole;

        if (_positions.Clear(role))
        {
            RefreshPins();
            UpdateStatus($"{BallRoleText.Describe(role)} cleared.");
            RaisePositionsChanged();
        }
        else
        {
            PlacementStatusText.Text = $"{BallRoleText.Describe(role)} was not placed, so there is nothing to clear.";
        }

        e.Handled = true;
    }

    private void RoleRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressRoleEvents || PlacementStatusText is null)
        {
            return;
        }

        PlacementStatusText.Text = $"Ready to place the {BallRoleText.Describe(SelectedRole)}.";
    }

    private async void RecaptureButton_Click(object sender, RoutedEventArgs e)
    {
        await CaptureFrameAsync().ConfigureAwait(true);
    }

    private void ClearCueButton_Click(object sender, RoutedEventArgs e) => ClearRole(BallRole.Cue);

    private void ClearTargetButton_Click(object sender, RoutedEventArgs e) => ClearRole(BallRole.Target);

    private void ClearBothButton_Click(object sender, RoutedEventArgs e)
    {
        var removed = _positions.ClearAll();
        RefreshPins();
        UpdateStatus(removed == 0
            ? "There was nothing to clear."
            : $"Cleared {removed} manual position{(removed == 1 ? string.Empty : "s")}.");

        if (removed > 0)
        {
            RaisePositionsChanged();
        }
    }

    private void ClearRole(BallRole role)
    {
        if (!_positions.Clear(role))
        {
            PlacementStatusText.Text = $"{BallRoleText.Describe(role)} was not placed, so there is nothing to clear.";
            return;
        }

        RefreshPins();
        UpdateStatus($"{BallRoleText.Describe(role)} cleared.");
        RaisePositionsChanged();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
