using System;
using OverlayAssistant.Core.Rendering;

namespace OverlayAssistant.Core.Tests;

public static class CalibrationGeometryTests
{
    public static void Run()
    {
        StandardCanvas();
        SmallCanvas();
        DegenerateCanvas();
        Shapes();
        Determinism();
    }

    private static void StandardCanvas()
    {
        var geometry = CalibrationGeometry.ForCanvas(1920, 1080);

        Check.Equal(5, geometry.Points.Count, "five calibration points are produced");
        Check.Equal(2, geometry.Shapes.Count, "two sample shapes are produced");
        Check.False(geometry.IsEmpty, "a normal canvas is not empty");

        var centre = geometry.Points[0];
        Check.Close(960, centre.X, 1e-9, "centre point X is the canvas midpoint");
        Check.Close(540, centre.Y, 1e-9, "centre point Y is the canvas midpoint");
        Check.Equal("P1 centre", centre.Label, "centre point is labelled");

        var labels = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach (var point in geometry.Points)
        {
            Check.True(point.Label.Length > 0, "every point has a label");
            labels.Add(point.Label);
            Check.True(
                point.X >= 0 && point.X <= geometry.WidthDips &&
                point.Y >= 0 && point.Y <= geometry.HeightDips,
                $"point {point.Label} stays inside the canvas");
        }

        Check.Equal(geometry.Points.Count, labels.Count, "point labels are unique");
    }

    private static void SmallCanvas()
    {
        var geometry = CalibrationGeometry.ForCanvas(100, 80);

        Check.Equal(5, geometry.Points.Count, "small canvas still yields five points");
        foreach (var point in geometry.Points)
        {
            Check.True(
                point.X >= 0 && point.X <= 100 && point.Y >= 0 && point.Y <= 80,
                $"point {point.Label} stays inside a small canvas");
        }

        // 240x180 -> 5% = 9 px, above the 8 px floor.
        var medium = CalibrationGeometry.ForCanvas(240, 180);
        Check.Close(9, medium.Points[1].X, 1e-9, "margin follows 5% of the short side");

        // 4000x2000 -> 5% = 100 px, clamped to the 48 px ceiling.
        var large = CalibrationGeometry.ForCanvas(4000, 2000);
        Check.Close(48, large.Points[1].X, 1e-9, "margin is clamped to 48 DIP on large canvases");
    }

    private static void DegenerateCanvas()
    {
        Check.True(CalibrationGeometry.ForCanvas(0, 1080).IsEmpty, "zero width yields empty geometry");
        Check.True(CalibrationGeometry.ForCanvas(1920, 0).IsEmpty, "zero height yields empty geometry");
        Check.True(CalibrationGeometry.ForCanvas(-10, -10).IsEmpty, "negative size yields empty geometry");
        Check.True(CalibrationGeometry.ForCanvas(double.NaN, 100).IsEmpty, "NaN size yields empty geometry");
        Check.True(CalibrationGeometry.ForCanvas(double.PositiveInfinity, 100).IsEmpty, "infinite size yields empty geometry");
        Check.Equal(0, CalibrationGeometry.Empty.Points.Count, "empty geometry has no points");
        Check.Equal(0, CalibrationGeometry.Empty.Shapes.Count, "empty geometry has no shapes");
    }

    private static void Shapes()
    {
        var geometry = CalibrationGeometry.ForCanvas(1920, 1080);
        var outline = geometry.Shapes[0];
        var ring = geometry.Shapes[1];

        Check.Equal(CalibrationShapeKind.Outline, outline.Kind, "first shape is the sample outline");
        Check.True(
            outline.Bounds.X >= 0 && outline.Bounds.Y >= 0 &&
            outline.Bounds.Right <= geometry.WidthDips &&
            outline.Bounds.Bottom <= geometry.HeightDips,
            "sample outline stays inside the canvas");
        Check.Equal("Sample outline", outline.Label, "outline is labelled");

        Check.Equal(CalibrationShapeKind.Circle, ring.Kind, "second shape is the centre ring");
        Check.Close(ring.Bounds.Width, ring.Bounds.Height, 1e-9, "centre ring is circular");
        Check.Close(960, ring.Bounds.CenterX, 1e-9, "centre ring is horizontally centred");
        Check.Close(540, ring.Bounds.CenterY, 1e-9, "centre ring is vertically centred");
        Check.Equal("Centre ring", ring.Label, "ring is labelled");
    }

    private static void Determinism()
    {
        var first = CalibrationGeometry.ForCanvas(1280, 720);
        var second = CalibrationGeometry.ForCanvas(1280, 720);

        Check.Equal(first.Points.Count, second.Points.Count, "geometry is deterministic (point count)");
        for (var index = 0; index < first.Points.Count; index++)
        {
            Check.Close(first.Points[index].X, second.Points[index].X, 1e-12, $"point {index} X is deterministic");
            Check.Close(first.Points[index].Y, second.Points[index].Y, 1e-12, $"point {index} Y is deterministic");
            Check.Equal(first.Points[index].Label, second.Points[index].Label, $"point {index} label is deterministic");
        }
    }
}
