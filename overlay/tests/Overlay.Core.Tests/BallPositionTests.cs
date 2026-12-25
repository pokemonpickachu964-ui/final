using System;
using System.Collections.Generic;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Selection;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// Manual ball positions: the click store, which source supplies which ball, and the mapping from a
/// click on the displayed table image to a frame pixel and then to an overlay DIP.
/// </summary>
/// <remarks>
/// The expected numbers below were computed twice - by hand and with an independent Python
/// calculation - because this environment has no .NET SDK and the suite cannot be executed here.
/// The arithmetic is therefore cross-checked; the C# itself is not compiled here.
/// </remarks>
public static class BallPositionTests
{
    private static readonly PhysicalRect FullHdCapture = new(0, 0, 1920, 1080);

    private static readonly PhysicalRect OverlayOverFullHd = new(0, 0, 1920, 1080);

    public static void Run()
    {
        EmptySet();
        PlacingAndClearing();
        Modes();
        Validation();
        Fitting();
        ClickMapping();
        Projection();
        Captions();
    }

    private static ManualBallPosition Ball(BallRole role, double x, double y) =>
        new(role, new PhysicalPoint(x, y), 1920, 1080, FullHdCapture, DateTimeOffset.UnixEpoch);

    private static BallPositionSet Placed(params ManualBallPosition[] positions)
    {
        var set = new BallPositionSet();

        foreach (var position in positions)
        {
            set.Place(position);
        }

        return set;
    }

    private static void EmptySet()
    {
        var set = new BallPositionSet();

        Check.Equal(BallPositionMode.Automatic, set.Mode, "a new set is in automatic mode");
        Check.Equal(0, set.Count, "a new set holds no position");
        Check.False(set.HasAny, "a new set has nothing");
        Check.False(set.Has(BallRole.Cue), "no cue ball is placed");
        Check.False(set.Has(BallRole.Target), "no target ball is placed");
        Check.Null(set.TryGet(BallRole.Cue), "TryGet returns null for an unplaced ball");
        Check.Equal(0, set.StoredPositions.Count, "no position is stored");
        Check.Equal(0, set.ActivePositions.Count, "no position is in use");
        Check.False(set.BlocksAutomatic(BallRole.Cue), "automatic detection may supply the cue ball");
        Check.Equal(string.Empty, set.DescribeAutomaticBlock(BallRole.Cue), "there is no block to explain");
        Check.Equal(
            "automatic detection is active; no manual position is stored",
            set.Describe(),
            "the mode line names the source");
    }

    private static void PlacingAndClearing()
    {
        var cue = Ball(BallRole.Cue, 960, 540);
        var target = Ball(BallRole.Target, 120, 90);
        var set = Placed(cue);

        Check.Equal(1, set.Count, "one position is stored");
        Check.True(set.Has(BallRole.Cue), "the cue ball is stored");
        Check.False(set.Has(BallRole.Target), "the target ball is not stored");
        Check.Equal(BallRole.Cue, set.TryGet(BallRole.Cue)!.Role, "the stored role is the cue ball");
        Check.Equal(BallPositionSource.Manual, set.TryGet(BallRole.Cue)!.Source, "a click is always manual");
        Check.Equal(0, set.ActivePositions.Count, "a click does not become active in automatic mode");
        Check.Equal(
            "automatic detection is active; 1 manual position stored but not in use (cue ball)",
            set.Describe(),
            "a stored click is reported as not in use");

        Check.Equal(
            "cue ball: manual at frame (960, 540) of 1920x1080",
            cue.Describe(),
            "a position describes its role, provenance and coordinate");

        Check.Equal(
            "manual at frame (960, 540) of 1920x1080",
            cue.DescribeCoordinates(),
            "the coordinate text carries the provenance and the frame size");

        set.SetMode(BallPositionMode.Manual);

        Check.Equal(1, set.ActivePositions.Count, "the click is in use in manual mode");
        Check.True(set.BlocksAutomatic(BallRole.Cue), "automatic detection may not supply the placed cue ball");
        Check.False(set.BlocksAutomatic(BallRole.Target), "the unplaced target ball is still automatic");
        Check.True(
            set.DescribeAutomaticBlock(BallRole.Cue).Contains("manual click", StringComparison.Ordinal),
            "the block names the reason");
        Check.Equal(
            "manual placement is active; cue ball: manual at frame (960, 540) of 1920x1080 | " +
            "target ball: not placed",
            set.Describe(),
            "the manual line names every role");

        set.Place(target);

        Check.Equal(2, set.Count, "both positions are stored");
        Check.Equal(2, set.ActivePositions.Count, "both positions are in use");
        Check.Equal(BallRole.Cue, set.ActivePositions[0].Role, "the cue ball comes first");
        Check.Equal(BallRole.Target, set.ActivePositions[1].Role, "the target ball comes second");

        // Placing the same role again moves it: one position per role, never two.
        set.Place(Ball(BallRole.Cue, 700, 400));

        Check.Equal(2, set.Count, "replacing a role does not add a second position");
        Check.Close(700.0, set.TryGet(BallRole.Cue)!.FramePoint.X, 0.001, "the cue ball moved in x");
        Check.Close(400.0, set.TryGet(BallRole.Cue)!.FramePoint.Y, 0.001, "the cue ball moved in y");

        Check.True(set.Clear(BallRole.Target), "clearing a placed role reports a change");
        Check.Equal(1, set.Count, "one position remains");
        Check.False(set.Clear(BallRole.Target), "clearing an empty role reports no change");
        Check.Equal(1, set.Count, "nothing else was removed");

        Check.Equal(1, set.ClearAll(), "clear both reports what it removed");
        Check.Equal(0, set.Count, "both positions are gone");
        Check.Equal(0, set.ClearAll(), "clearing an empty set removes nothing");
        Check.True(
            set.Describe().Contains("target ball: not placed", StringComparison.Ordinal),
            "the cleared role is reported as not placed");
    }

    private static void Modes()
    {
        var set = Placed(Ball(BallRole.Cue, 960, 540), Ball(BallRole.Target, 120, 90));
        set.SetMode(BallPositionMode.Manual);

        Check.Equal(2, set.ActivePositions.Count, "manual mode uses both clicks");

        set.SetMode(BallPositionMode.Automatic);

        Check.Equal(0, set.ActivePositions.Count, "automatic mode uses no click");
        Check.Equal(2, set.StoredPositions.Count, "switching modes does not lose the clicks");
        Check.False(set.BlocksAutomatic(BallRole.Cue), "automatic mode blocks nothing");
        Check.Equal(string.Empty, set.DescribeAutomaticBlock(BallRole.Target), "nothing is blocked to explain");
        Check.Equal(
            "automatic detection is active; 2 manual positions stored but not in use " +
            "(cue ball, target ball)",
            set.Describe(),
            "both stored clicks are reported as not in use");

        set.SetMode(BallPositionMode.Manual);

        Check.Equal(2, set.ActivePositions.Count, "switching back reuses the stored clicks");
        Check.True(set.BlocksAutomatic(BallRole.Cue), "the cue ball is manual again");
        Check.True(set.BlocksAutomatic(BallRole.Target), "the target ball is manual again");
        Check.Equal(2, set.StoredPositions.Count, "the store never duplicated a role");

        Check.Throws<ArgumentOutOfRangeException>(
            () => set.SetMode((BallPositionMode)7),
            "an unknown mode is rejected");
        Check.Equal(BallPositionMode.Manual, set.Mode, "a rejected mode did not change the set");
    }

    private static void Validation()
    {
        Check.Throws<ArgumentOutOfRangeException>(
            () => new ManualBallPosition(BallRole.Cue, new PhysicalPoint(double.NaN, 10), 1920, 1080, FullHdCapture, DateTimeOffset.UnixEpoch),
            "a NaN coordinate is rejected");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new ManualBallPosition(BallRole.Cue, new PhysicalPoint(10, double.PositiveInfinity), 1920, 1080, FullHdCapture, DateTimeOffset.UnixEpoch),
            "an infinite coordinate is rejected");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new ManualBallPosition(BallRole.Cue, new PhysicalPoint(1921, 540), 1920, 1080, FullHdCapture, DateTimeOffset.UnixEpoch),
            "a coordinate beyond the frame width is rejected");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new ManualBallPosition(BallRole.Cue, new PhysicalPoint(960, -0.5), 1920, 1080, FullHdCapture, DateTimeOffset.UnixEpoch),
            "a coordinate above the frame is rejected");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new ManualBallPosition(BallRole.Cue, new PhysicalPoint(960, 540), 0, 1080, FullHdCapture, DateTimeOffset.UnixEpoch),
            "a frame without a pixel size is rejected");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new ManualBallPosition(BallRole.Cue, new PhysicalPoint(960, 540), 1920, 1080, PhysicalRect.Empty, DateTimeOffset.UnixEpoch),
            "a position without a capture rectangle is rejected");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new ManualBallPosition((BallRole)7, new PhysicalPoint(960, 540), 1920, 1080, FullHdCapture, DateTimeOffset.UnixEpoch),
            "an unknown role is rejected");
        Check.DoesNotThrow(
            () => new ManualBallPosition(BallRole.Target, new PhysicalPoint(1920, 1080), 1920, 1080, FullHdCapture, DateTimeOffset.UnixEpoch),
            "the bottom-right frame corner is a valid click");

        var set = new BallPositionSet();

        Check.Throws<ArgumentNullException>(() => set.Place(null!), "a null position is rejected");
        Check.Throws<ArgumentOutOfRangeException>(() => set.Has((BallRole)7), "an unknown role is rejected when read");
        Check.Throws<ArgumentOutOfRangeException>(() => set.Clear((BallRole)7), "an unknown role is rejected when cleared");

        var cue = Ball(BallRole.Cue, 960, 540);

        Check.Throws<ArgumentOutOfRangeException>(
            () => new OverlayManualBall(cue, new PhysicalPoint(10, 10), 0),
            "a marker with no radius is rejected");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new OverlayManualBall(cue, new PhysicalPoint(double.NaN, 10), 12),
            "a marker at a non-finite centre is rejected");
        Check.Throws<ArgumentNullException>(
            () => new OverlayManualBall(null!, new PhysicalPoint(10, 10), 12),
            "a marker without a position is rejected");
    }

    private static void Fitting()
    {
        Check.True(
            PlacementCoordinateMapper.TryComputeFit(1920, 1080, 800, 600, out var wide, out var wideError),
            $"a full-HD frame fits a 800x600 panel ({wideError})");
        Check.Close(0.4166667, wide.Scale, 0.0000001, "the smaller ratio wins");
        Check.Close(800.0, wide.DisplayWidth, 0.001, "the width fills the panel");
        Check.Close(450.0, wide.DisplayHeight, 0.001, "the height keeps the aspect ratio");
        Check.Close(0.0, wide.OffsetX, 0.001, "no band is left on the left");
        Check.Close(75.0, wide.OffsetY, 0.001, "the band is split evenly above and below");
        Check.True(wide.IsUsable, "a computed fit is usable");

        Check.True(
            PlacementCoordinateMapper.TryComputeFit(1920, 1080, 600, 800, out var tall, out _),
            "a full-HD frame fits a tall panel");
        Check.Close(0.3125, tall.Scale, 0.0000001, "a tall panel is limited by the width");
        Check.Close(337.5, tall.DisplayHeight, 0.001, "the displayed height follows the scale");
        Check.Close(231.25, tall.OffsetY, 0.001, "the tall panel leaves a band above and below");

        Check.True(
            PlacementCoordinateMapper.TryComputeFit(500, 500, 1000, 400, out var square, out _),
            "a square frame fits a wide panel");
        Check.Close(0.8, square.Scale, 0.0000001, "the height limits a wide panel");
        Check.Close(300.0, square.OffsetX, 0.001, "a wide panel leaves a band on both sides");
        Check.Close(0.0, square.OffsetY, 0.001, "a wide panel leaves no vertical band");

        Check.True(
            PlacementCoordinateMapper.TryComputeFit(1920, 1080, 1920, 1080, out var exact, out _),
            "a panel the size of the frame fits it");
        Check.Close(1.0, exact.Scale, 0.0000001, "the frame is shown at 100%");
        Check.Close(0.0, exact.OffsetX, 0.001, "an exact fit has no band");

        Check.False(
            PlacementCoordinateMapper.TryComputeFit(1920, 1080, 0, 600, out _, out var noWidth),
            "a panel without a width is refused");
        Check.True(noWidth.Contains("no size", StringComparison.Ordinal), "the refusal explains the missing size");
        Check.False(
            PlacementCoordinateMapper.TryComputeFit(1920, 1080, double.NaN, 600, out _, out _),
            "a NaN panel size is refused");
        Check.False(
            PlacementCoordinateMapper.TryComputeFit(0, 1080, 800, 600, out _, out var noFrame),
            "a frame without pixels is refused");
        Check.True(noFrame.Contains("no pixel size", StringComparison.Ordinal), "the refusal explains the frame");
        Check.False(default(ImageFit).IsUsable, "an unset fit cannot be used");
    }

    private static void ClickMapping()
    {
        PlacementCoordinateMapper.TryComputeFit(1920, 1080, 800, 600, out var fit, out _);

        Check.True(
            PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(400, 300), fit, 1920, 1080, out var centre, out var error),
            $"a click in the middle of the image maps ({error})");
        Check.Close(960.0, centre.X, 0.001, "the centre click maps to the middle column");
        Check.Close(540.0, centre.Y, 0.001, "the centre click maps to the middle row");

        Check.True(
            PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(0, 75), fit, 1920, 1080, out var topLeft, out _),
            "the top-left corner of the image maps");
        Check.Close(0.0, topLeft.X, 0.001, "the top-left corner is frame x 0");
        Check.Close(0.0, topLeft.Y, 0.001, "the top-left corner is frame y 0, not panel y 0");

        Check.True(
            PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(800, 525), fit, 1920, 1080, out var bottomRight, out _),
            "the bottom-right corner of the image maps");
        Check.Close(1920.0, bottomRight.X, 0.001, "the bottom-right corner is the frame width");
        Check.Close(1080.0, bottomRight.Y, 0.001, "the bottom-right corner is the frame height");
        Check.True(bottomRight.X <= 1920.0 && bottomRight.Y <= 1080.0, "a corner click never leaves the frame");

        Check.False(
            PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(400, 74.9), fit, 1920, 1080, out _, out var band),
            "a click in the empty band above the image is refused");
        Check.True(band.Contains("outside the table image", StringComparison.Ordinal), "the refusal says why");
        Check.False(
            PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(800.5, 300), fit, 1920, 1080, out _, out _),
            "a click just past the right edge is refused");
        Check.False(
            PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(double.NaN, 300), fit, 1920, 1080, out _, out _),
            "a non-finite click is refused");
        Check.False(
            PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(400, 300), default, 1920, 1080, out _, out var unlaid),
            "a click is refused before the image was laid out");
        Check.True(unlaid.Contains("laid out", StringComparison.Ordinal), "the refusal explains the layout");
        Check.False(
            PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(400, 300), fit, 0, 1080, out _, out _),
            "a click is refused for a frame without pixels");

        // The point of the whole mapping: the same table point maps to the same frame pixel whatever
        // the panel size is, so "across screen sizes" is a property, not a hope.
        PlacementCoordinateMapper.TryComputeFit(1920, 1080, 1600, 1200, out var bigFit, out _);
        PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(800, 600), bigFit, 1920, 1080, out var bigPoint, out _);
        Check.Close(centre.X, bigPoint.X, 0.001, "a larger window maps to the same frame column");
        Check.Close(centre.Y, bigPoint.Y, 0.001, "a larger window maps to the same frame row");

        PlacementCoordinateMapper.TryComputeFit(1920, 1080, 600, 800, out var tallFit, out _);
        PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(300, 400), tallFit, 1920, 1080, out var tallPoint, out _);
        Check.Close(960.0, tallPoint.X, 0.001, "a portrait window maps to the same column");
        Check.Close(540.0, tallPoint.Y, 0.001, "a portrait window maps to the same row");

        PlacementCoordinateMapper.TryComputeFit(500, 500, 1000, 400, out var squareFit, out _);
        PlacementCoordinateMapper.TryMapPanelPointToFrame(new PhysicalPoint(400, 200), squareFit, 500, 500, out var squarePoint, out _);
        Check.Close(125.0, squarePoint.X, 0.001, "a horizontally banded panel maps the column");
        Check.Close(250.0, squarePoint.Y, 0.001, "a horizontally banded panel maps the row");
    }

    private static OverlayManualBall Marker(
        ManualBallPosition position,
        PhysicalRect overlayBounds,
        double dpiScale)
    {
        var projected = PlacementCoordinateMapper.TryProject(
            position, overlayBounds, dpiScale, out var ball, out var error);

        Check.True(projected, $"a clicked position projects onto the overlay ({error})");
        Check.NotNull(ball, "a projected marker exists");

        return ball!;
    }

    private static void Projection()
    {
        var cue = Ball(BallRole.Cue, 960, 540);
        var marker = Marker(cue, OverlayOverFullHd, 1.0);

        Check.Close(960.0, marker.Centre.X, 0.001, "the marker keeps the desktop column");
        Check.Close(540.0, marker.Centre.Y, 0.001, "the marker keeps the desktop row");
        Check.Close(
            PlacementCoordinateMapper.MarkerRadiusDips,
            marker.Radius,
            0.001,
            "the marker uses the fixed marker radius");
        Check.Equal(BallRole.Cue, marker.Role, "the marker keeps the role");
        Check.Equal(BallPositionSource.Manual, marker.Source, "the marker is manual");
        Check.Equal("cue (manual)", marker.Label, "the chip names the ball and its provenance");

        var hidpi = Marker(cue, OverlayOverFullHd, 2.0);
        Check.Close(480.0, hidpi.Centre.X, 0.001, "a 200% overlay halves the DIPs");
        Check.Close(270.0, hidpi.Centre.Y, 0.001, "a 200% overlay halves both axes");

        var target = Ball(BallRole.Target, 120, 90);
        Check.Equal("target (manual)", Marker(target, OverlayOverFullHd, 1.0).Label,
            "the target chip names its provenance");

        // A capture may be a scaled copy of the region: the scaling is derived, not assumed.
        var scaled = new ManualBallPosition(
            BallRole.Cue,
            new PhysicalPoint(960, 540),
            1920,
            1080,
            new PhysicalRect(200, 100, 960, 540),
            DateTimeOffset.UnixEpoch);

        var scaledMarker = Marker(scaled, OverlayOverFullHd, 1.0);
        Check.Close(680.0, scaledMarker.Centre.X, 0.001, "a half-size capture doubles the desktop column");
        Check.Close(370.0, scaledMarker.Centre.Y, 0.001, "a half-size capture doubles the desktop row");

        // The overlay may sit at a different origin, and on a different monitor DPI.
        var offsetMarker = Marker(scaled, new PhysicalRect(100, 50, 1920, 1080), 1.0);
        Check.Close(580.0, offsetMarker.Centre.X, 0.001, "the overlay origin is removed");
        Check.Close(320.0, offsetMarker.Centre.Y, 0.001, "the overlay origin is removed on both axes");

        var offsetHidpi = Marker(scaled, new PhysicalRect(100, 50, 1920, 1080), 2.0);
        Check.Close(290.0, offsetHidpi.Centre.X, 0.001, "origin and DPI are both applied");

        var nanDpi = Marker(cue, OverlayOverFullHd, double.NaN);
        Check.Close(960.0, nanDpi.Centre.X, 0.001, "an unusable DPI falls back to 100%");

        Check.False(
            PlacementCoordinateMapper.TryProject(cue, PhysicalRect.Empty, 1.0, out var notPlaced, out var overlayError),
            "nothing is projected onto an unplaced overlay");
        Check.Null(notPlaced, "no marker is produced without an overlay");
        Check.True(
            overlayError.Contains("has not been placed", StringComparison.Ordinal),
            "the refusal explains the unplaced overlay");

        Check.False(
            PlacementCoordinateMapper.TryProject(null!, OverlayOverFullHd, 1.0, out _, out _),
            "nothing is projected without a position");

        var subPixel = new ManualBallPosition(
            BallRole.Target,
            new PhysicalPoint(100.25, 50.5),
            1920,
            1080,
            new PhysicalRect(0, 0, 960, 540),
            DateTimeOffset.UnixEpoch);

        var fractional = Marker(subPixel, new PhysicalRect(0, 0, 960, 540), 1.0);
        Check.Close(50.125, fractional.Centre.X, 0.0001, "sub-pixel clicks stay sub-pixel");
        Check.Close(25.25, fractional.Centre.Y, 0.0001, "sub-pixel clicks stay sub-pixel in y");

        var set = Placed(Ball(BallRole.Cue, 960, 540), Ball(BallRole.Target, 120, 90));

        Check.True(
            PlacementCoordinateMapper.TryProjectAll(set.StoredPositions, OverlayOverFullHd, 1.0, out var all, out var allError),
            $"both positions project together ({allError})");
        Check.Equal(2, all.Count, "both markers are produced");
        Check.Equal(BallRole.Cue, all[0].Role, "the cue marker comes first");
        Check.Equal(BallRole.Target, all[1].Role, "the target marker comes second");

        Check.False(
            PlacementCoordinateMapper.TryProjectAll(
                Array.Empty<ManualBallPosition>(), OverlayOverFullHd, 1.0, out var none, out var noneError),
            "an empty selection is refused rather than drawn");
        Check.Equal(0, none.Count, "no marker is produced for an empty selection");
        Check.True(
            noneError.Contains("No manual position", StringComparison.Ordinal),
            "the refusal says nothing was placed");
        Check.Throws<ArgumentNullException>(
            () => PlacementCoordinateMapper.TryProjectAll(null!, OverlayOverFullHd, 1.0, out _, out _),
            "a null selection is rejected");

        Check.False(
            PlacementCoordinateMapper.TryProjectAll(
                set.StoredPositions, PhysicalRect.Empty, 1.0, out var emptyOverlay, out _),
            "an unplaced overlay refuses the whole selection");
        Check.Equal(0, emptyOverlay.Count, "nothing is left half-drawn");
    }

    private static void Captions()
    {
        Check.Equal(
            "No manual position has been placed",
            PlacementCoordinateMapper.DescribeCaption(Array.Empty<ManualBallPosition>()),
            "an empty selection says so");

        Check.Equal(
            "1 manual position: cue ball - placed by click, not detected",
            PlacementCoordinateMapper.DescribeCaption(new[] { Ball(BallRole.Cue, 960, 540) }),
            "one position names the role and the provenance");

        Check.Equal(
            "2 manual positions: cue ball, target ball - placed by click, not detected",
            PlacementCoordinateMapper.DescribeCaption(new[] { Ball(BallRole.Cue, 960, 540), Ball(BallRole.Target, 120, 90) }),
            "two positions name both roles");

        Check.Throws<ArgumentNullException>(
            () => PlacementCoordinateMapper.DescribeCaption(null!),
            "a null selection has no caption");

        Check.Equal("cue", BallRoleText.ShortName(BallRole.Cue), "the short name is used in chips");
        Check.Equal("target ball", BallRoleText.Describe(BallRole.Target), "the long name is used in sentences");
        Check.Equal("manual", BallRoleText.DescribeSource(BallPositionSource.Manual), "the manual provenance word");
        Check.Equal("automatic", BallRoleText.DescribeSource(BallPositionSource.Automatic), "the automatic provenance word");
        Check.Equal("manual placement", BallRoleText.DescribeMode(BallPositionMode.Manual), "the manual mode word");
        Check.Equal("automatic detection", BallRoleText.DescribeMode(BallPositionMode.Automatic), "the automatic mode word");

        var modes = new List<string>
        {
            new BallPositionSet().Describe(),
            Placed(Ball(BallRole.Cue, 960, 540)).Describe(),
        };

        foreach (var text in modes)
        {
            Check.True(
                text.Contains("automatic detection is active", StringComparison.Ordinal),
                "an automatic-mode line always names the source");
        }
    }
}
