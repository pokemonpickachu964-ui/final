using System;
using System.Collections.Generic;
using System.Globalization;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Selection;

/// <summary>Which ball of the designated pair a position describes.</summary>
public enum BallRole
{
    /// <summary>The ball the cue strikes.</summary>
    Cue = 0,

    /// <summary>
    /// The ball a person designated as the target. The application never infers it, never proposes
    /// one and never derives a direction, contact point or prediction from it.
    /// </summary>
    Target = 1,
}

/// <summary>Where a ball position came from.</summary>
public enum BallPositionSource
{
    /// <summary>Clicked (or tapped) by a person on the table image.</summary>
    Manual = 0,

    /// <summary>Produced by a detector, for example the cue detector or the tracker.</summary>
    Automatic = 1,
}

/// <summary>Which source supplies the designated ball positions right now.</summary>
public enum BallPositionMode
{
    /// <summary>
    /// Positions come from the person's clicks. Automatic detection does not supply the cue ball or
    /// the target ball while this mode is active and a manual position exists.
    /// </summary>
    Manual = 0,

    /// <summary>
    /// Positions come from the detectors. Manual clicks are kept (so switching back does not lose
    /// them) but are not in use and are not drawn.
    /// </summary>
    Automatic = 1,
}

/// <summary>
/// The single place where roles, sources and modes are turned into words, so the control panel,
/// the overlay chips and the tests cannot drift apart.
/// </summary>
public static class BallRoleText
{
    public static bool IsDefined(BallRole role) => role is BallRole.Cue or BallRole.Target;

    /// <summary>"cue ball" / "target ball", for sentences.</summary>
    public static string Describe(BallRole role) => role == BallRole.Cue ? "cue ball" : "target ball";

    /// <summary>"cue" / "target", for chips and lists.</summary>
    public static string ShortName(BallRole role) => role == BallRole.Cue ? "cue" : "target";

    /// <summary>"manual" / "automatic", for provenance.</summary>
    public static string DescribeSource(BallPositionSource source) =>
        source == BallPositionSource.Manual ? "manual" : "automatic";

    /// <summary>"manual placement" / "automatic detection", for the active-mode line.</summary>
    public static string DescribeMode(BallPositionMode mode) =>
        mode == BallPositionMode.Manual ? "manual placement" : "automatic detection";
}

/// <summary>
/// One ball position a person picked by clicking the captured table image.
/// </summary>
/// <remarks>
/// The position is stored in captured-frame pixels together with the frame size and the rectangle
/// the frame was captured from. Keeping that context with the point is what makes the projection
/// onto the overlay reproducible: the frame may be a scaled copy of the desktop region, and the
/// overlay may sit at a different origin and a different DPI. Immutable on purpose - replacing a
/// position means replacing the object, so nothing can edit a coordinate after it was drawn.
/// </remarks>
public sealed class ManualBallPosition
{
    public ManualBallPosition(
        BallRole role,
        PhysicalPoint framePoint,
        int framePixelWidth,
        int framePixelHeight,
        PhysicalRect captureBounds,
        DateTimeOffset placedAt)
    {
        if (!BallRoleText.IsDefined(role))
        {
            throw new ArgumentOutOfRangeException(
                nameof(role), role, "A ball role must be cue or target.");
        }

        if (!IsFinite(framePoint))
        {
            throw new ArgumentOutOfRangeException(
                nameof(framePoint), framePoint, "A clicked position must be a finite point.");
        }

        if (framePixelWidth <= 0 || framePixelHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(framePixelWidth),
                framePixelWidth,
                "A clicked position needs the pixel size of the frame it was clicked on.");
        }

        if (framePoint.X < 0.0 || framePoint.X > framePixelWidth ||
            framePoint.Y < 0.0 || framePoint.Y > framePixelHeight)
        {
            throw new ArgumentOutOfRangeException(
                nameof(framePoint),
                framePoint,
                "A clicked position must lie inside the captured frame.");
        }

        if (captureBounds.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(
                nameof(captureBounds),
                captureBounds,
                "A clicked position needs the rectangle the frame was captured from.");
        }

        Role = role;
        FramePoint = framePoint;
        FramePixelWidth = framePixelWidth;
        FramePixelHeight = framePixelHeight;
        CaptureBounds = captureBounds;
        PlacedAt = placedAt;
    }

    public BallRole Role { get; }

    /// <summary>The point in captured-frame pixels, measured from the frame's top-left corner.</summary>
    public PhysicalPoint FramePoint { get; }

    public int FramePixelWidth { get; }

    public int FramePixelHeight { get; }

    /// <summary>The desktop rectangle the frame was captured from, in physical pixels.</summary>
    public PhysicalRect CaptureBounds { get; }

    public DateTimeOffset PlacedAt { get; }

    /// <summary>Always <see cref="BallPositionSource.Manual"/>: the type only describes clicks.</summary>
    public BallPositionSource Source => BallPositionSource.Manual;

    /// <summary>"manual at frame (x, y) of WxH" - the provenance and the coordinate together.</summary>
    public string DescribeCoordinates() => string.Format(
        CultureInfo.InvariantCulture,
        "manual at frame ({0:0.##}, {1:0.##}) of {2}x{3}",
        FramePoint.X,
        FramePoint.Y,
        FramePixelWidth,
        FramePixelHeight);

    /// <summary>"cue ball: manual at frame (x, y) of WxH".</summary>
    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "{0}: {1}",
        BallRoleText.Describe(Role),
        DescribeCoordinates());

    private static bool IsFinite(PhysicalPoint point) =>
        !double.IsNaN(point.X) && !double.IsNaN(point.Y) &&
        !double.IsInfinity(point.X) && !double.IsInfinity(point.Y);
}

/// <summary>
/// The cue-ball and target-ball positions the application is currently using, plus which source
/// supplies them.
/// </summary>
/// <remarks>
/// <para>
/// Only one position per role exists at a time, so placing again moves (replaces) it. The mode is
/// the answer to "where do positions come from": in <see cref="BallPositionMode.Manual"/> the
/// stored clicks are active and automatic detection must not supply those roles; in
/// <see cref="BallPositionMode.Automatic"/> the clicks are kept but inactive, so nothing is lost by
/// switching modes to compare the two sources.
/// </para>
/// <para>
/// Nothing is persisted: a coordinate means nothing without the frame it was clicked on, and that
/// frame is deleted when the placement window closes.
/// </para>
/// </remarks>
public sealed class BallPositionSet
{
    private readonly ManualBallPosition?[] _stored = new ManualBallPosition?[2];

    /// <summary>Automatic, because that is what the application did before clicks existed.</summary>
    public BallPositionMode Mode { get; private set; } = BallPositionMode.Automatic;

    public int Count
    {
        get
        {
            var count = 0;

            foreach (var position in _stored)
            {
                if (position is not null)
                {
                    count++;
                }
            }

            return count;
        }
    }

    public bool HasAny => Count > 0;

    /// <summary>True when a click is stored for the role, whatever the mode is.</summary>
    public bool Has(BallRole role) => _stored[Index(role)] is not null;

    /// <summary>The stored click for a role, or null when that ball has not been placed.</summary>
    public ManualBallPosition? TryGet(BallRole role) => _stored[Index(role)];

    /// <summary>Every stored click, cue first, regardless of mode.</summary>
    public IReadOnlyList<ManualBallPosition> StoredPositions
    {
        get
        {
            var list = new List<ManualBallPosition>(2);

            foreach (var position in _stored)
            {
                if (position is not null)
                {
                    list.Add(position);
                }
            }

            return list.AsReadOnly();
        }
    }

    /// <summary>The clicks that are actually in use: all of them in manual mode, none otherwise.</summary>
    public IReadOnlyList<ManualBallPosition> ActivePositions =>
        Mode == BallPositionMode.Manual
            ? StoredPositions
            : Array.Empty<ManualBallPosition>();

    /// <summary>Stores a click, replacing the previous one for the same role.</summary>
    public void Place(ManualBallPosition position)
    {
        if (position is null)
        {
            throw new ArgumentNullException(nameof(position));
        }

        _stored[Index(position.Role)] = position;
    }

    /// <summary>Removes the click for one role; returns true when something was removed.</summary>
    public bool Clear(BallRole role)
    {
        var index = Index(role);
        var had = _stored[index] is not null;
        _stored[index] = null;
        return had;
    }

    /// <summary>Removes both clicks; returns how many were removed.</summary>
    public int ClearAll()
    {
        var removed = Count;
        _stored[0] = null;
        _stored[1] = null;
        return removed;
    }

    public void SetMode(BallPositionMode mode)
    {
        if (mode is not (BallPositionMode.Manual or BallPositionMode.Automatic))
        {
            throw new ArgumentOutOfRangeException(
                nameof(mode), mode, "A position mode must be manual or automatic.");
        }

        Mode = mode;
    }

    /// <summary>True when a click supplies this role right now (manual mode plus a stored click).</summary>
    public bool IsManualActive(BallRole role) =>
        Mode == BallPositionMode.Manual && _stored[Index(role)] is not null;

    /// <summary>
    /// True when automatic detection must not supply this role. This is the rule behind "do not run
    /// automatic detection for manually selected balls": a detector may never overwrite or shadow a
    /// position a person placed.
    /// </summary>
    public bool BlocksAutomatic(BallRole role) => IsManualActive(role);

    /// <summary>Why automatic detection cannot supply the role, or empty when it can.</summary>
    public string DescribeAutomaticBlock(BallRole role)
    {
        if (!IsManualActive(role))
        {
            return string.Empty;
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "The {0} position comes from a manual click, so automatic detection does not supply it. " +
            "Clear the manual position or switch to automatic detection.",
            BallRoleText.Describe(role));
    }

    /// <summary>One line the control panel can show verbatim, naming the source of every role.</summary>
    public string Describe()
    {
        if (Mode == BallPositionMode.Automatic)
        {
            if (!HasAny)
            {
                return "automatic detection is active; no manual position is stored";
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "automatic detection is active; {0} manual position{1} stored but not in use ({2})",
                Count,
                Count == 1 ? string.Empty : "s",
                JoinRoles(StoredPositions));
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "manual placement is active; cue ball: {0} | target ball: {1}",
            DescribeRole(BallRole.Cue),
            DescribeRole(BallRole.Target));
    }

    private string DescribeRole(BallRole role) =>
        _stored[Index(role)] is { } position ? position.DescribeCoordinates() : "not placed";

    private static string JoinRoles(IReadOnlyList<ManualBallPosition> positions)
    {
        var roles = new List<string>(positions.Count);

        foreach (var position in positions)
        {
            roles.Add(BallRoleText.Describe(position.Role));
        }

        return string.Join(", ", roles);
    }

    private static int Index(BallRole role) => role switch
    {
        BallRole.Cue => 0,
        BallRole.Target => 1,
        _ => throw new ArgumentOutOfRangeException(
            nameof(role), role, "A ball role must be cue or target."),
    };
}
