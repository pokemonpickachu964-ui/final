using System;
using System.Collections.Generic;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Rendering;

public enum CalibrationShapeKind
{
    Outline = 0,
    Circle = 1,
}

/// <summary>A labelled point of the test drawing layer, in DIPs relative to the overlay.</summary>
public readonly struct CalibrationPoint
{
    public CalibrationPoint(double x, double y, string label)
    {
        X = x;
        Y = y;
        Label = label;
    }

    public double X { get; }

    public double Y { get; }

    public string Label { get; }
}

/// <summary>A labelled shape of the test drawing layer, in DIPs relative to the overlay.</summary>
public readonly struct CalibrationShape
{
    public CalibrationShape(CalibrationShapeKind kind, PhysicalRect bounds, string label)
    {
        Kind = kind;
        Bounds = bounds;
        Label = label;
    }

    public CalibrationShapeKind Kind { get; }

    public PhysicalRect Bounds { get; }

    public string Label { get; }
}

/// <summary>
/// Geometry for the test drawing layer: a few clearly labelled calibration points plus a
/// sample outline. These are UI test visuals only - they are not detections, not a table
/// model and not a prediction.
/// </summary>
public sealed class CalibrationGeometry
{
    public const double MinMarginDips = 8.0;

    public const double MaxMarginDips = 48.0;

    private CalibrationGeometry(
        double widthDips,
        double heightDips,
        IReadOnlyList<CalibrationPoint> points,
        IReadOnlyList<CalibrationShape> shapes)
    {
        WidthDips = widthDips;
        HeightDips = heightDips;
        Points = points;
        Shapes = shapes;
    }

    public double WidthDips { get; }

    public double HeightDips { get; }

    public IReadOnlyList<CalibrationPoint> Points { get; }

    public IReadOnlyList<CalibrationShape> Shapes { get; }

    public bool IsEmpty => Points.Count == 0 && Shapes.Count == 0;

    public static CalibrationGeometry Empty { get; } = new(
        0,
        0,
        Array.Empty<CalibrationPoint>(),
        Array.Empty<CalibrationShape>());

    /// <summary>
    /// Builds the calibration layer for a canvas of the given DIP size. Non-positive or
    /// non-finite sizes produce <see cref="Empty"/> rather than throwing, because a window
    /// can be measured at zero size while it is being created or moved between monitors.
    /// </summary>
    public static CalibrationGeometry ForCanvas(double widthDips, double heightDips)
    {
        if (double.IsNaN(widthDips) || double.IsNaN(heightDips) ||
            double.IsInfinity(widthDips) || double.IsInfinity(heightDips) ||
            widthDips <= 0 || heightDips <= 0)
        {
            return Empty;
        }

        var margin = Math.Clamp(
            Math.Min(widthDips, heightDips) * 0.05,
            MinMarginDips,
            MaxMarginDips);

        // Keep the inset meaningful even for very small canvases.
        margin = Math.Min(margin, Math.Min(widthDips, heightDips) / 4.0);

        var points = new[]
        {
            new CalibrationPoint(widthDips / 2.0, heightDips / 2.0, "P1 centre"),
            new CalibrationPoint(margin, margin, "P2 top-left"),
            new CalibrationPoint(widthDips - margin, margin, "P3 top-right"),
            new CalibrationPoint(widthDips - margin, heightDips - margin, "P4 bottom-right"),
            new CalibrationPoint(margin, heightDips - margin, "P5 bottom-left"),
        };

        var innerWidth = Math.Max(1.0, widthDips - (2 * margin));
        var innerHeight = Math.Max(1.0, heightDips - (2 * margin));
        var ringRadius = Math.Max(4.0, Math.Min(widthDips, heightDips) * 0.12);

        var shapes = new[]
        {
            new CalibrationShape(
                CalibrationShapeKind.Outline,
                new PhysicalRect(margin, margin, innerWidth, innerHeight),
                "Sample outline"),
            new CalibrationShape(
                CalibrationShapeKind.Circle,
                new PhysicalRect(
                    (widthDips / 2.0) - ringRadius,
                    (heightDips / 2.0) - ringRadius,
                    ringRadius * 2,
                    ringRadius * 2),
                "Centre ring"),
        };

        return new CalibrationGeometry(widthDips, heightDips, points, shapes);
    }
}
