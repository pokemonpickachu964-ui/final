using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.App.Rendering;

/// <summary>
/// Draws a detected table boundary. Deliberately a separate element from
/// <see cref="CalibrationSurface"/>: the calibration test layer is a UI fixture, this layer is
/// detection output, and the two are never visible at the same time.
/// </summary>
/// <remarks>
/// The surface draws nothing until <see cref="Show"/> is called with projected corners, so a
/// failed or missing detection cannot be mistaken for a real one.
/// </remarks>
public sealed class DetectionSurface : FrameworkElement
{
    private static readonly Brush Fill = CreateBrush(Color.FromArgb(28, 255, 196, 0));
    private static readonly Brush LabelBackground = CreateBrush(Color.FromArgb(210, 20, 20, 20));
    private static readonly Brush LabelBrush = CreateBrush(Color.FromArgb(245, 255, 214, 90));
    private static readonly Brush CornerBrush = CreateBrush(Color.FromArgb(240, 255, 214, 90));
    private static readonly Pen BoundaryPen = CreatePen(Color.FromArgb(235, 255, 196, 0), 2.0);
    private static readonly Pen CornerPen = CreatePen(Color.FromArgb(220, 0, 0, 0), 1.0);
    private static readonly Typeface LabelTypeface = new("Segoe UI");

    private IReadOnlyList<PhysicalPoint> _corners = Array.Empty<PhysicalPoint>();
    private string _caption = string.Empty;
    private double _dpiScale = 1.0;

    public bool HasBoundary => _corners.Count == 4;

    /// <summary>Shows a boundary. Corners must already be projected to overlay DIPs.</summary>
    public void Show(IReadOnlyList<PhysicalPoint> corners, string caption, double dpiScale)
    {
        if (corners is null)
        {
            throw new ArgumentNullException(nameof(corners));
        }

        if (corners.Count != 4)
        {
            throw new ArgumentException("A detected boundary has four corners.", nameof(corners));
        }

        _corners = corners;
        _caption = caption ?? string.Empty;
        _dpiScale = dpiScale <= 0 ? 1.0 : dpiScale;

        InvalidateVisual();
    }

    /// <summary>Removes the boundary; the surface then renders nothing at all.</summary>
    public void Clear()
    {
        _corners = Array.Empty<PhysicalPoint>();
        _caption = string.Empty;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (drawingContext is null || !HasBoundary)
        {
            return;
        }

        var geometry = new StreamGeometry();

        using (var context = geometry.Open())
        {
            context.BeginFigure(ToPoint(_corners[0]), isFilled: true, isClosed: true);

            for (var index = 1; index < _corners.Count; index++)
            {
                context.LineTo(ToPoint(_corners[index]), isStroked: true, isSmoothJoin: false);
            }
        }

        geometry.Freeze();

        drawingContext.DrawGeometry(Fill, BoundaryPen, geometry);

        foreach (var corner in _corners)
        {
            var centre = ToPoint(corner);
            drawingContext.DrawEllipse(CornerBrush, CornerPen, centre, 3.5, 3.5);
        }

        if (_caption.Length > 0)
        {
            var origin = ToPoint(_corners[0]);
            DrawCaption(drawingContext, _caption, new Point(origin.X, Math.Max(4, origin.Y - 26)));
        }
    }

    private void DrawCaption(DrawingContext drawingContext, string text, Point origin)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            13,
            LabelBrush,
            _dpiScale <= 0 ? 1.0 : _dpiScale);

        var box = new Rect(
            origin.X - 4,
            origin.Y - 3,
            formatted.Width + 8,
            formatted.Height + 6);

        drawingContext.DrawRectangle(LabelBackground, null, box);
        drawingContext.DrawText(formatted, origin);
    }

    private static Point ToPoint(PhysicalPoint point) => new(point.X, point.Y);

    private static Brush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Color color, double thickness)
    {
        var pen = new Pen(CreateBrush(color), thickness);
        pen.Freeze();
        return pen;
    }
}
