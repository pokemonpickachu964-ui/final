using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Selection;

namespace OverlayAssistant.App.Rendering;

/// <summary>
/// Draws the ball positions a person placed by clicking, with the provenance spelled out on each
/// marker.
/// </summary>
/// <remarks>
/// <para>
/// This is user input, not detection output, so it must not look like anything the detectors draw:
/// not the calibration fixture (blue/white test rings), not the table boundary (amber), not tracked
/// balls (mint rings with "#id"), not the cue ball the detector found (warm white). A manual marker
/// is a violet ring for the cue ball and a coral ring for the target ball, each with a dashed halo,
/// a crosshair and a "cue (manual)" / "target (manual)" chip. The crosshair is the point: a click
/// says "here", so the exact pixel is visible rather than implied by a circle.
/// </para>
/// <para>
/// The same surface is used by the overlay (coordinates in overlay DIPs) and by the placement window
/// (coordinates in the displayed image), because a marker is just a centre and a radius in the space
/// it is drawn in. Nothing is drawn until <see cref="Show"/> is called, and an empty list clears the
/// surface rather than leaving the previous markers behind.
/// </para>
/// </remarks>
public sealed class ManualPositionSurface : FrameworkElement
{
    private static readonly Brush CueLabelBackground = CreateBrush(Color.FromArgb(220, 26, 12, 40));
    private static readonly Brush CueLabelBrush = CreateBrush(Color.FromArgb(245, 226, 196, 255));
    private static readonly Brush TargetLabelBackground = CreateBrush(Color.FromArgb(220, 40, 18, 10));
    private static readonly Brush TargetLabelBrush = CreateBrush(Color.FromArgb(245, 255, 214, 186));
    private static readonly Brush CaptionBrush = CreateBrush(Color.FromArgb(240, 240, 226, 255));
    private static readonly Brush CaptionBackground = CreateBrush(Color.FromArgb(205, 20, 12, 32));

    private static readonly Pen CuePen = CreatePen(Color.FromArgb(245, 200, 140, 255), 2.0);
    private static readonly Pen CueHaloPen = CreatePen(Color.FromArgb(150, 200, 140, 255), 1.0, dashed: true);
    private static readonly Pen TargetPen = CreatePen(Color.FromArgb(245, 255, 150, 110), 2.0);
    private static readonly Pen TargetHaloPen = CreatePen(Color.FromArgb(150, 255, 150, 110), 1.0, dashed: true);
    private static readonly Typeface LabelTypeface = new("Segoe UI");

    private IReadOnlyList<OverlayManualBall> _balls = Array.Empty<OverlayManualBall>();
    private string _caption = string.Empty;
    private double _dpiScale = 1.0;

    public bool HasPositions => _balls.Count > 0;

    public int PositionCount => _balls.Count;

    /// <summary>
    /// Shows the placed markers. Centre and radius must already be in the target space. The chips are
    /// always drawn: they are the only thing that says a marker came from a click.
    /// </summary>
    public void Show(IReadOnlyList<OverlayManualBall> balls, string caption, double dpiScale)
    {
        _balls = balls ?? throw new ArgumentNullException(nameof(balls));
        _caption = caption ?? string.Empty;
        _dpiScale = dpiScale <= 0 ? 1.0 : dpiScale;

        InvalidateVisual();
    }

    /// <summary>Removes every marker; the surface then renders nothing at all.</summary>
    public void Clear()
    {
        _balls = Array.Empty<OverlayManualBall>();
        _caption = string.Empty;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (drawingContext is null)
        {
            return;
        }

        foreach (var ball in _balls)
        {
            var centre = ToPoint(ball.Centre);
            var isCue = ball.Role == BallRole.Cue;
            var pen = isCue ? CuePen : TargetPen;
            var halo = isCue ? CueHaloPen : TargetHaloPen;
            var haloRadius = ball.Radius + 4.0;

            drawingContext.DrawEllipse(null, pen, centre, ball.Radius, ball.Radius);
            drawingContext.DrawEllipse(null, halo, centre, haloRadius, haloRadius);

            // The crosshair marks the exact coordinate the person clicked, not a measured centre.
            var arm = ball.Radius * 1.6;
            drawingContext.DrawLine(pen, new Point(centre.X - arm, centre.Y), new Point(centre.X + arm, centre.Y));
            drawingContext.DrawLine(pen, new Point(centre.X, centre.Y - arm), new Point(centre.X, centre.Y + arm));

            DrawChip(
                drawingContext,
                ball.Label,
                new Point(centre.X + haloRadius + 3.0, centre.Y - haloRadius - 15.0),
                isCue ? CueLabelBackground : TargetLabelBackground,
                isCue ? CueLabelBrush : TargetLabelBrush);
        }

        if (_caption.Length > 0 && _balls.Count > 0)
        {
            DrawChip(drawingContext, _caption, new Point(8.0, 8.0), CaptionBackground, CaptionBrush);
        }
    }

    private void DrawChip(DrawingContext drawingContext, string text, Point origin, Brush background, Brush foreground)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            12,
            foreground,
            _dpiScale <= 0 ? 1.0 : _dpiScale);

        var box = new Rect(origin.X - 3, origin.Y - 2, formatted.Width + 6, formatted.Height + 4);
        drawingContext.DrawRectangle(background, null, box);
        drawingContext.DrawText(formatted, origin);
    }

    private static Point ToPoint(PhysicalPoint point) => new(point.X, point.Y);

    private static Brush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Color color, double thickness, bool dashed = false)
    {
        var pen = new Pen(CreateBrush(color), thickness);

        if (dashed)
        {
            pen.DashStyle = DashStyles.Dash;
        }

        pen.Freeze();
        return pen;
    }
}
