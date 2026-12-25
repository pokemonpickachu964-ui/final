using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Rendering;

namespace OverlayAssistant.App.Rendering;

/// <summary>
/// The overlay's drawing layer. Renders only the UI test visuals from
/// <see cref="CalibrationGeometry"/>: labelled points and a sample outline. Nothing here
/// detects, calibrates or predicts anything - later phases replace this element with a
/// capture/render surface.
/// </summary>
public sealed class CalibrationSurface : FrameworkElement
{
    private static readonly Brush BackgroundTint = CreateBrush(Color.FromArgb(20, 0, 120, 200));
    private static readonly Brush PointFill = CreateBrush(Color.FromArgb(235, 255, 255, 255));
    private static readonly Brush LabelBrush = CreateBrush(Color.FromArgb(235, 255, 255, 255));
    private static readonly Brush AccentBrush = CreateBrush(Color.FromArgb(220, 90, 220, 255));

    private static readonly Pen BorderPen = CreatePen(Color.FromArgb(200, 90, 220, 255), 2.0);
    private static readonly Pen OutlinePen = CreatePen(Color.FromArgb(180, 90, 220, 255), 1.5);
    private static readonly Pen RingPen = CreatePen(Color.FromArgb(170, 255, 210, 90), 1.5);
    private static readonly Pen PointPen = CreatePen(Color.FromArgb(230, 0, 0, 0), 1.0);
    private static readonly Brush ShadowBrush = CreateBrush(Color.FromArgb(190, 0, 0, 0));
    private static readonly Typeface LabelTypeface = new("Segoe UI");

    private CalibrationGeometry _geometry = CalibrationGeometry.Empty;
    private double _dpiScale = 1.0;

    /// <summary>Recomputes the layer for the current size and repaints.</summary>
    public void Refresh(double dpiScale)
    {
        _dpiScale = dpiScale <= 0 ? 1.0 : dpiScale;
        var width = ActualWidth;
        var height = ActualHeight;

        _geometry = width > 0 && height > 0
            ? CalibrationGeometry.ForCanvas(width, height)
            : CalibrationGeometry.Empty;

        InvalidateVisual();
    }

    public CalibrationGeometry Geometry => _geometry;

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (drawingContext is null)
        {
            return;
        }

        var width = ActualWidth;
        var height = ActualHeight;

        if (width <= 0 || height <= 0)
        {
            return;
        }

        // Subtle tint so the surface is visible against any desktop wallpaper.
        drawingContext.DrawRectangle(BackgroundTint, null, new Rect(0, 0, width, height));
        drawingContext.DrawRectangle(null, BorderPen, new Rect(1, 1, Math.Max(1, width - 2), Math.Max(1, height - 2)));

        if (_geometry.IsEmpty)
        {
            DrawText(drawingContext, "Overlay surface - waiting for layout", new Point(16, 16), 14);
            return;
        }

        foreach (var shape in _geometry.Shapes)
        {
            var rect = ToRect(shape.Bounds);
            if (shape.Kind == CalibrationShapeKind.Outline)
            {
                drawingContext.DrawRectangle(null, OutlinePen, rect);
                DrawText(drawingContext, shape.Label, new Point(rect.X, rect.Y - 20), 12, AccentBrush);
            }
            else
            {
                var radius = Math.Min(rect.Width, rect.Height) / 2.0;
                drawingContext.DrawEllipse(null, RingPen, new Point(rect.X + radius, rect.Y + radius), radius, radius);
                DrawText(drawingContext, shape.Label, new Point(rect.X, rect.Bottom + 6), 12, LabelBrush);
            }
        }

        foreach (var point in _geometry.Points)
        {
            var centre = new Point(point.X, point.Y);
            drawingContext.DrawEllipse(PointFill, PointPen, centre, 4.0, 4.0);
            drawingContext.DrawLine(OutlinePen, new Point(centre.X - 12, centre.Y), new Point(centre.X + 12, centre.Y));
            drawingContext.DrawLine(OutlinePen, new Point(centre.X, centre.Y - 12), new Point(centre.X, centre.Y + 12));
            DrawText(drawingContext, point.Label, new Point(centre.X + 10, centre.Y - 22), 12, LabelBrush);
        }

        DrawText(
            drawingContext,
            "UI test layer: calibration points and a sample outline - not detections or predictions",
            new Point(16, height - 28),
            12,
            AccentBrush);
    }

    private static Rect ToRect(PhysicalRect bounds) => new(bounds.X, bounds.Y, bounds.Width, bounds.Height);

    private void DrawText(DrawingContext drawingContext, string text, Point origin, double fontSize, Brush? brush = null)
    {
        var pixelsPerDip = _dpiScale <= 0 ? 1.0 : _dpiScale;

        var body = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            fontSize,
            brush ?? LabelBrush,
            pixelsPerDip);

        var shadow = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            fontSize,
            ShadowBrush,
            pixelsPerDip);

        // Shadow keeps labels readable on light and dark backgrounds.
        drawingContext.DrawText(shadow, new Point(origin.X + 1, origin.Y + 1));
        drawingContext.DrawText(body, origin);
    }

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
