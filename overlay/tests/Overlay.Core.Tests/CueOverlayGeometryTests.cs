using System;
using OverlayAssistant.Core.Cue;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// The cue overlay: the three coordinate spaces, and the rule that confirmed and uncertain parts
/// stay distinguishable all the way to what is drawn.
/// </summary>
public static class CueOverlayGeometryTests
{
    private static readonly PhysicalRect Capture = new(0, 0, 640, 480);

    public static void Run()
    {
        Identity();
        Scaling();
        Dpi();
        ConfirmedVersusUncertain();
        Refusals();
        RadiusLimits();
        Labels();
        ModelGuards();
    }

    private static CueDetectionResult Parse(string payload)
    {
        var parsed = CueDetectionParser.TryParse(payload, out var result, out var error);
        Check.True(parsed, "payload parses for the geometry tests (" + error + ")");
        return result!;
    }

    private static OverlayCue Project(
        CueDetectionResult result,
        PhysicalRect? capture = null,
        int frameWidth = 640,
        int frameHeight = 480,
        PhysicalRect? overlay = null,
        double dpi = 1.0)
    {
        var projected = CueOverlayGeometry.TryProject(
            result,
            capture ?? Capture,
            frameWidth,
            frameHeight,
            overlay ?? Capture,
            dpi,
            out var cue,
            out var error);

        Check.True(projected, "projection succeeds (" + error + ")");
        Check.NotNull(cue, "a projected cue is produced");
        return cue!;
    }

    private static void Identity()
    {
        var cue = Project(Parse(CuePayloads.Detected));

        Check.True(cue.HasCueBall, "the cue ball is projected");
        Check.True(cue.HasStick, "the stick is projected");
        Check.Close(201.0, cue.CueBallCentre!.Value.X, 0.001, "cue-ball x is unchanged");
        Check.Close(240.6, cue.CueBallCentre.Value.Y, 0.001, "cue-ball y is unchanged");
        Check.Close(7.56, cue.CueBallRadius, 0.001, "the radius is unchanged at 1:1");
        Check.Close(193.22, cue.StickStart!.Value.X, 0.001, "the tip is unchanged");
        Check.Close(137.84, cue.StickEnd!.Value.Y, 0.001, "the butt is unchanged");
        Check.Close(44.81, cue.StickConfidence, 0.0001, "the stick confidence is carried");
    }

    private static void Scaling()
    {
        var capture = new PhysicalRect(100, 50, 800, 600);
        var overlay = new PhysicalRect(100, 50, 800, 600);
        var cue = Project(Parse(CuePayloads.Detected), capture, 640, 480, overlay);

        Check.Close(100 + (201.0 * 1.25), cue.CueBallCentre!.Value.X, 0.001,
            "the cue ball follows the capture scale");
        Check.Close(50 + (240.6 * 1.25), cue.CueBallCentre.Value.Y, 0.001,
            "the cue ball follows the capture offset");
        Check.Close(7.56 * 1.25, cue.CueBallRadius, 0.001, "the radius follows the capture scale");
    }

    private static void Dpi()
    {
        var overlay = new PhysicalRect(0, 0, 1280, 960);
        var cue = Project(Parse(CuePayloads.Detected), overlay: overlay, dpi: 2.0);

        Check.Close(201.0 / 2.0, cue.CueBallCentre!.Value.X, 0.001,
            "overlay DIPs are half the device pixels at 200%");
        Check.Close(7.56 / 2.0, cue.CueBallRadius, 0.001, "the radius is expressed in DIPs");
    }

    private static void ConfirmedVersusUncertain()
    {
        var detected = Project(Parse(CuePayloads.Detected));
        Check.True(detected.CueBallConfirmed, "a detected cue ball is confirmed");
        Check.True(detected.StickConfirmed, "a detected stick is confirmed");
        Check.False(detected.StickTruncated, "a full stick is not truncated");

        var partial = Project(Parse(CuePayloads.Partial));
        Check.True(partial.CueBallConfirmed, "the cue ball stays confirmed on a partial frame");
        Check.False(partial.StickConfirmed, "a partial stick is not confirmed");
        Check.True(partial.StickTruncated, "the truncation reaches the overlay");

        var ambiguous = Project(Parse(CuePayloads.Ambiguous));
        Check.False(ambiguous.CueBallConfirmed, "an ambiguous cue ball is not confirmed");
        Check.True(ambiguous.HasCueBall, "the leading candidate is still drawn");
        Check.False(ambiguous.StickConfirmed, "a stick on an ambiguous frame is not confirmed");
        Check.True(ambiguous.Caption.Contains("uncertain", StringComparison.Ordinal),
            "the caption says the cue ball is uncertain");

        var noStick = Project(Parse(CuePayloads.DetectedWithoutStick));
        Check.True(noStick.CueBallConfirmed, "a cue ball without a stick is still confirmed");
        Check.False(noStick.HasStick, "no stick means nothing is drawn for it");
    }

    private static void Refusals()
    {
        Refused(null, "a missing result draws nothing");
        Refused(Parse(CuePayloads.NoTable), "a no_table frame draws nothing");
        Refused(Parse(CuePayloads.InvalidInput), "an invalid frame draws nothing");
        Refused(Parse(CuePayloads.NoCue), "a frame with no cue draws nothing");

        var detected = Parse(CuePayloads.Detected);
        var projected = CueOverlayGeometry.TryProject(
            detected, PhysicalRect.Empty, 640, 480, Capture, 1.0, out _, out var noCapture);
        Check.False(projected, "an unknown capture rectangle is refused");
        Check.True(noCapture.Length > 0, "the refusal explains itself");

        projected = CueOverlayGeometry.TryProject(
            detected, Capture, 0, 480, Capture, 1.0, out _, out var noPixels);
        Check.False(projected, "a frame without a pixel size is refused");
        Check.True(noPixels.Length > 0, "the pixel refusal explains itself");

        projected = CueOverlayGeometry.TryProject(
            detected, Capture, 640, 480, PhysicalRect.Empty, 1.0, out _, out var noOverlay);
        Check.False(projected, "an unplaced overlay is refused");
        Check.True(noOverlay.Length > 0, "the overlay refusal explains itself");
    }

    private static void Refused(CueDetectionResult? result, string name)
    {
        var projected = CueOverlayGeometry.TryProject(
            result, Capture, 640, 480, Capture, 1.0, out var cue, out var error);
        Check.False(projected, name);
        Check.Null(cue, name + " (nothing is produced)");
        Check.True(error.Length > 0, name + " (a reason is reported)");
    }

    private static void RadiusLimits()
    {
        var big = CueDetectionResult.Create(
            CueDetectionStatus.CueDetected,
            CueBallStatus.Detected,
            CueStickStatus.NotFound,
            CueStickAssociation.None,
            new CueBallCandidate(
                new PhysicalPoint(10, 10), 5000.0, 0.9, "white",
                1.0, 1.0, 1.0, 1.0, 1.0, 3.0, 250.0),
            null,
            null);
        var cue = Project(big);
        Check.Equal(CueOverlayGeometry.MaxDrawableRadiusDips, cue.CueBallRadius,
            "an absurd radius is clamped to the maximum");

        var small = CueDetectionResult.Create(
            CueDetectionStatus.CueDetected,
            CueBallStatus.Detected,
            CueStickStatus.NotFound,
            CueStickAssociation.None,
            new CueBallCandidate(
                new PhysicalPoint(10, 10), 0.4, 0.9, "white",
                1.0, 1.0, 1.0, 1.0, 1.0, 3.0, 250.0),
            null,
            null);
        cue = Project(small);
        Check.Equal(CueOverlayGeometry.MinDrawableRadiusDips, cue.CueBallRadius,
            "a tiny radius is clamped to the minimum");
    }

    private static void Labels()
    {
        var detected = Parse(CuePayloads.Detected);
        var caption = CueOverlayGeometry.DescribeCaption(detected);
        Check.True(caption.Contains("cue ball", StringComparison.Ordinal), "the caption names the cue ball");
        Check.True(caption.Contains("stick", StringComparison.Ordinal), "the caption names the stick");

        var label = CueOverlayGeometry.DescribeLabel(detected);
        Check.True(label.Contains("confirmed", StringComparison.Ordinal), "the label says confirmed");
        Check.True(label.Contains("tip_at_ball", StringComparison.Ordinal),
            "the label reports the association");

        var ambiguous = CueOverlayGeometry.DescribeLabel(Parse(CuePayloads.Ambiguous));
        Check.True(ambiguous.Contains("uncertain", StringComparison.Ordinal),
            "an ambiguous label says uncertain");

        var partial = CueOverlayGeometry.DescribeLabel(Parse(CuePayloads.Partial));
        Check.True(partial.Contains("partial", StringComparison.Ordinal), "a clipped stick is partial");
        Check.True(partial.Contains("truncated", StringComparison.Ordinal),
            "the label marks the truncation");

        var noCue = CueOverlayGeometry.DescribeCaption(Parse(CuePayloads.NoCue));
        Check.True(noCue.Contains("No cue ball", StringComparison.Ordinal),
            "an empty frame says so plainly");

        var failure = CueOverlayGeometry.DescribeCaption(Parse(CuePayloads.NoTable));
        Check.True(failure.Contains("failed", StringComparison.Ordinal),
            "a failure never reads as a negative");
    }

    private static void ModelGuards()
    {
        Check.Throws<ArgumentNullException>(
            () => CueOverlayGeometry.DescribeCaption(null!), "a null result is refused");
        Check.Throws<ArgumentNullException>(
            () => CueOverlayGeometry.DescribeLabel(null!), "a null result has no label");
        Check.Throws<ArgumentException>(
            () => new OverlayCue(
                new PhysicalPoint(1, 1), 4.0, true, 0.9,
                new PhysicalPoint(2, 2), null, true, 0.8, false, "caption", "label"),
            "a half segment is refused");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new OverlayCue(null, -1.0, false, 0.0, null, null, false, 0.0, false, "", ""),
            "a negative radius is refused");
        Check.DoesNotThrow(
            () => new OverlayCue(null, 0.0, false, 0.0, null, null, false, 0.0, false, "", ""),
            "an empty cue is a legal model (it is simply not drawn)");
    }
}
