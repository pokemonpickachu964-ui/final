using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OverlayAssistant.Core.Cue;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.App.Rendering;

/// <summary>
/// Draws the cue ball and the visible cue stick, with confirmed and uncertain parts told apart.
/// </summary>
/// <remarks>
/// <para>
/// This is detection output, so it must not look like the calibration test layer (blue/white test
/// rings), the table boundary (amber) or the tracked balls (mint). The cue ball is drawn as a warm
/// white ring, the stick as a warm shaft line.
/// </para>
/// <para>
/// Confirmed parts are solid; an uncertain cue ball (ambiguous) and a partial or disputed stick are
/// dashed and dimmer, and carry a "partial"/"uncertain" chip. Nothing is drawn until
/// <see cref="Show"/> is called, so a failed frame cannot leave stale cue markings behind.
/// </para>
/// </remarks>
public sealed class CueSurface : FrameworkElement
{
    private static readonly Brush LabelBackground = CreateBrush(Color.FromArgb(215, 26, 20, 8));
    private static readonly Brush LabelBrush = CreateBrush(Color.FromArgb(245, 255, 236, 190));
    private static readonly Brush CaptionBrush = CreateBrush(Color.FromArgb(240, 255, 246, 214));
    private static readonly Brush CaptionBackground = CreateBrush(Color.FromArgb(205, 26, 20, 8));

    private static readonly Pen ConfirmedBallPen = CreatePen(Color.FromArgb(245, 255, 248, 214), 2.0);
    private static readonly Pen UncertainBallPen = CreatePen(Color.FromArgb(190, 255, 214, 140), 1.5, dashed: true);
    private static readonly Pen ConfirmedStickPen = CreatePen(Color.FromArgb(235, 236, 205, 160), 3.0);
    private static readonly Pen UncertainStickPen = CreatePen(Color.FromArgb(185, 236, 190, 130), 2.0, dashed: true);
    private static readonly Typeface LabelTypeface = new("Segoe UI");

    private OverlayCue? _cue;
    private bool _showLabels = true;
    private double _dpiScale = 1.0;

    /// <summary>True when something is drawn (a cue ball, a stick, or both).</summary>
    public bool HasCue => _cue is { } cue && (cue.HasCueBall || cue.HasStick);

    /// <summary>True when the drawn cue ball is the confirmed one.</summary>
    public bool CueBallConfirmed => _cue?.CueBallConfirmed == true;

    /// <summary>True when the drawn stick is fully visible and unambiguous.</summary>
    public bool StickConfirmed => _cue?.StickConfirmed == true;

    /// <summary>Shows a projected cue. Positions must already be in overlay DIPs.</summary>
    public void Show(OverlayCue cue, bool showLabels, double dpiScale)
    {
        _cue = cue ?? throw new ArgumentNullException(nameof(cue));
        _showLabels = showLabels;
        _dpiScale = dpiScale <= 0 ? 1.0 : dpiScale;

        InvalidateVisual();
    }

    /// <summary>Turns the small text chips on or off without changing what is drawn.</summary>
    public void SetLabelsVisible(bool visible)
    {
        if (_showLabels == visible)
        {
            return;
        }

        _showLabels = visible;
        InvalidateVisual();
    }

    /// <summary>Removes the cue ball and the stick; the surface then renders nothing.</summary>
    public void Clear()
    {
        _cue = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (drawingContext is null)
        {
            return;
        }

        var cue = _cue;
        if (cue is null)
        {
            return;
        }

        if (cue.HasStick)
        {
            var start = ToPoint(cue.StickStart!.Value);
            var end = ToPoint(cue.StickEnd!.Value);
            var pen = cue.StickConfirmed ? ConfirmedStickPen : UncertainStickPen;

            drawingContext.DrawLine(pen, start, end);
        }

        if (cue.HasCueBall)
        {
            var centre = ToPoint(cue.CueBallCentre!.Value);
            var pen = cue.CueBallConfirmed ? ConfirmedBallPen : UncertainBallPen;

            drawingContext.DrawEllipse(null, pen, centre, cue.CueBallRadius, cue.CueBallRadius);

            if (_showLabels)
            {
                var ballLabel = string.Format(
                    CultureInfo.InvariantCulture,
                    "cue {0} {1:0.00}",
                    cue.CueBallConfirmed ? "confirmed" : "uncertain",
                    cue.CueBallConfidence);

                DrawChip(
                    drawingContext,
                    ballLabel,
                    new Point(centre.X + cue.CueBallRadius + 3.0, centre.Y - cue.CueBallRadius - 15.0),
                    LabelBackground,
                    LabelBrush);
            }
        }

        if (_showLabels && cue.HasStick)
        {
            var middle = new Point(
                (ToPoint(cue.StickStart!.Value).X + ToPoint(cue.StickEnd!.Value).X) / 2.0,
                (ToPoint(cue.StickStart.Value).Y + ToPoint(cue.StickEnd.Value).Y) / 2.0);

            var stickLabel = string.Format(
                CultureInfo.InvariantCulture,
                "stick {0} {1:0.00}{2}",
                cue.StickConfirmed ? "confirmed" : "partial/uncertain",
                cue.StickConfidence,
                cue.StickTruncated ? " (cut off)" : string.Empty);

            DrawChip(drawingContext, stickLabel, new Point(middle.X + 4.0, middle.Y - 18.0),
                LabelBackground, LabelBrush);
        }

        if (cue.Caption.Length > 0)
        {
            DrawChip(drawingContext, cue.Caption, new Point(8.0, 30.0),
                CaptionBackground, CaptionBrush);
        }
    }

    private void DrawChip(
        DrawingContext drawingContext,
        string text,
        Point origin,
        Brush background,
        Brush foreground)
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
