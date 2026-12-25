using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.App.Rendering;

/// <summary>
/// Draws tracked balls, their ids and the playable region they were restricted to.
/// </summary>
/// <remarks>
/// <para>
/// This is detection output, so it must look nothing like the calibration test layer (blue/white
/// test rings) or the table boundary (amber). Tracked balls are mint, tentative tracks are dimmer
/// and dashed, lost tracks are grey and dashed, and each ball carries a small "#id" chip.
/// </para>
/// <para>
/// Nothing is drawn until <see cref="Show"/> is called with projected balls, so a failed or empty
/// detection cannot be mistaken for a confirmed ball.
/// </para>
/// </remarks>
public sealed class TrackingSurface : FrameworkElement
{
    private static readonly Brush LabelBackground = CreateBrush(Color.FromArgb(215, 8, 24, 18));
    private static readonly Brush LabelBrush = CreateBrush(Color.FromArgb(245, 140, 255, 200));
    private static readonly Brush CaptionBrush = CreateBrush(Color.FromArgb(240, 200, 255, 224));
    private static readonly Brush CaptionBackground = CreateBrush(Color.FromArgb(205, 8, 24, 18));

    private static readonly Pen ActivePen = CreatePen(Color.FromArgb(240, 90, 235, 170), 2.0);
    private static readonly Pen TentativePen = CreatePen(Color.FromArgb(190, 90, 235, 170), 1.5, dashed: true);
    private static readonly Pen LostPen = CreatePen(Color.FromArgb(170, 190, 190, 190), 1.5, dashed: true);
    private static readonly Pen RegionPen = CreatePen(Color.FromArgb(120, 90, 235, 170), 1.0, dashed: true);
    private static readonly Typeface LabelTypeface = new("Segoe UI");

    private IReadOnlyList<OverlayBall> _balls = Array.Empty<OverlayBall>();
    private IReadOnlyList<PhysicalPoint> _region = Array.Empty<PhysicalPoint>();
    private string _caption = string.Empty;
    private bool _showLabels = true;
    private double _dpiScale = 1.0;

    public bool HasBalls => _balls.Count > 0;

    public int BallCount => _balls.Count;

    /// <summary>Shows the projected balls. Positions must already be in overlay DIPs.</summary>
    public void Show(
        IReadOnlyList<OverlayBall> balls,
        IReadOnlyList<PhysicalPoint> region,
        string caption,
        bool showLabels,
        double dpiScale)
    {
        _balls = balls ?? throw new ArgumentNullException(nameof(balls));
        _region = region ?? Array.Empty<PhysicalPoint>();
        _caption = caption ?? string.Empty;
        _showLabels = showLabels;
        _dpiScale = dpiScale <= 0 ? 1.0 : dpiScale;

        InvalidateVisual();
    }

    /// <summary>Turns the per-ball id chips on or off without changing what is tracked.</summary>
    public void SetLabelsVisible(bool visible)
    {
        if (_showLabels == visible)
        {
            return;
        }

        _showLabels = visible;
        InvalidateVisual();
    }

    /// <summary>Removes every ball and the region outline; the surface then renders nothing.</summary>
    public void Clear()
    {
        _balls = Array.Empty<OverlayBall>();
        _region = Array.Empty<PhysicalPoint>();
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

        if (_region.Count == 4)
        {
            var regionGeometry = new StreamGeometry();

            using (var context = regionGeometry.Open())
            {
                context.BeginFigure(ToPoint(_region[0]), isFilled: false, isClosed: true);

                for (var index = 1; index < _region.Count; index++)
                {
                    context.LineTo(ToPoint(_region[index]), isStroked: true, isSmoothJoin: false);
                }
            }

            regionGeometry.Freeze();
            drawingContext.DrawGeometry(null, RegionPen, regionGeometry);
        }

        foreach (var ball in _balls)
        {
            var centre = ToPoint(ball.Centre);
            var pen = ball.State switch
            {
                TrackedBallState.Active => ActivePen,
                TrackedBallState.Tentative => TentativePen,
                _ => LostPen,
            };

            drawingContext.DrawEllipse(null, pen, centre, ball.Radius, ball.Radius);

            if (!_showLabels)
            {
                continue;
            }

            var label = string.Format(
                CultureInfo.InvariantCulture,
                "#{0} {1}",
                ball.TrackId,
                ball.State switch
                {
                    TrackedBallState.Active => "active",
                    TrackedBallState.Tentative => "tentative",
                    _ => "lost",
                });

            DrawChip(
                drawingContext,
                label,
                new Point(centre.X + ball.Radius + 3.0, centre.Y - ball.Radius - 15.0),
                LabelBackground,
                LabelBrush);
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
