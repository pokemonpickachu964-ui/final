using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OverlayAssistant.Core.Events;

namespace OverlayAssistant.App.Rendering;

/// <summary>
/// Draws the session-history panel: the last event statuses as text in the overlay corner.
/// </summary>
/// <remarks>
/// <para>
/// This is *not* detection output and it must not look like it. Every other layer draws geometry
/// (rings, lines, a boundary); this one draws a small slate panel of text lines with a coloured
/// status bar, anchored to the top-right corner, and nothing at all when it has no entries. It
/// therefore cannot be mistaken for a tracked ball (mint circles), a cue stick (warm shaft), a
/// table boundary (amber polygon) or the calibration fixture (blue test rings).
/// </para>
/// <para>
/// Only the newest few entries are drawn (<see cref="MaxLines"/>); the full, bounded history lives
/// in <see cref="SessionLog"/> and is shown in the control panel.
/// </para>
/// </remarks>
public sealed class EventSurface : FrameworkElement
{
    /// <summary>Newest entries drawn on the overlay.</summary>
    public const int MaxLines = 5;

    private static readonly Brush PanelBackground = CreateBrush(Color.FromArgb(220, 24, 30, 40));
    private static readonly Brush PanelBorder = CreateBrush(Color.FromArgb(200, 92, 122, 156));
    private static readonly Brush HeaderBrush = CreateBrush(Color.FromArgb(245, 226, 236, 248));
    private static readonly Brush LineBrush = CreateBrush(Color.FromArgb(230, 202, 214, 228));
    private static readonly Brush FooterBrush = CreateBrush(Color.FromArgb(200, 150, 168, 186));

    private static readonly Brush ShotBar = CreateBrush(Color.FromArgb(240, 91, 141, 239));
    private static readonly Brush MotionBar = CreateBrush(Color.FromArgb(235, 142, 134, 201));
    private static readonly Brush QuietBar = CreateBrush(Color.FromArgb(220, 138, 151, 166));
    private static readonly Brush FailureBar = CreateBrush(Color.FromArgb(240, 217, 115, 122));

    private static readonly Typeface PanelTypeface = new("Segoe UI");

    private IReadOnlyList<SessionEntry> _entries = Array.Empty<SessionEntry>();
    private string _header = string.Empty;
    private double _dpiScale = 1.0;

    /// <summary>True when the panel has something to draw.</summary>
    public bool HasEntries => _entries.Count > 0 || _header.Length > 0;

    /// <summary>Shows the newest entries. Positions are already irrelevant: this is text only.</summary>
    public void Show(IReadOnlyList<SessionEntry> entries, string header, double dpiScale)
    {
        _entries = entries ?? Array.Empty<SessionEntry>();
        _header = header ?? string.Empty;
        _dpiScale = dpiScale <= 0 ? 1.0 : dpiScale;

        InvalidateVisual();
    }

    /// <summary>Removes the panel; the surface then renders nothing.</summary>
    public void Clear()
    {
        _entries = Array.Empty<SessionEntry>();
        _header = string.Empty;

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (!HasEntries || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var scale = _dpiScale;
        var lines = new List<(string Text, Brush Bar)>();
        if (_header.Length > 0)
        {
            lines.Add((_header, PanelBorder));
        }

        var entries = new List<SessionEntry>(_entries);
        var start = Math.Max(0, entries.Count - MaxLines);
        for (var index = start; index < entries.Count; index++)
        {
            var entry = entries[index];
            lines.Add((entry.Describe(), BarFor(entry.Status)));
        }

        if (lines.Count == 0)
        {
            return;
        }

        const double padding = 8.0;
        const double barWidth = 3.0;
        const double lineGap = 3.0;
        var fontSize = 12.0;

        var formatted = new List<FormattedText>(lines.Count);
        var width = 0.0;
        var height = 0.0;
        foreach (var (text, _) in lines)
        {
            var block = CreateText(text, fontSize, LineBrush, scale);
            formatted.Add(block);
            width = Math.Max(width, block.Width);
            height += block.Height + lineGap;
        }

        var panelWidth = Math.Min(ActualWidth * 0.9, width + (padding * 2) + barWidth);
        var panelHeight = height + (padding * 2);
        var origin = new Point(
            Math.Max(padding, ActualWidth - panelWidth - (16.0 * scale)),
            16.0 * scale);

        var panel = new Rect(origin.X, origin.Y, panelWidth, panelHeight);
        drawingContext.DrawRoundedRectangle(PanelBackground, new Pen(PanelBorder, 1.0), panel, 4.0, 4.0);

        var cursorY = panel.Top + padding;
        var drawn = 0;
        foreach (var (_, bar) in lines)
        {
            if (drawn >= formatted.Count)
            {
                break;
            }

            var block = formatted[drawn];
            var barRect = new Rect(panel.Left + padding, cursorY + 1.0, barWidth, block.Height - 2.0);
            drawingContext.DrawRectangle(bar, null, barRect);
            drawingContext.DrawText(
                block,
                new Point(panel.Left + padding + barWidth + 5.0, cursorY));

            cursorY += block.Height + lineGap;
            drawn++;
        }
    }

    private static Brush BarFor(string status) => status switch
    {
        "shot_likely" => ShotBar,
        "motion_possible" or "insufficient_data" => MotionBar,
        "no_event" => QuietBar,
        _ => FailureBar,
    };

    private static FormattedText CreateText(
        string text,
        double fontSize,
        Brush brush,
        double dpiScale) => new(
        text,
        CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight,
        PanelTypeface,
        fontSize,
        brush,
        dpiScale <= 0 ? 1.0 : dpiScale)
    {
        MaxTextWidth = 360.0 * dpiScale,
        Trimming = TextTrimming.CharacterEllipsis,
    };

    private static Brush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
