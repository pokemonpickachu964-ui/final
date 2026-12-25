using System;
using System.Globalization;

namespace OverlayAssistant.Core.Geometry;

/// <summary>
/// A point in physical (device) pixels. The origin is the top-left of the virtual
/// screen, which can be negative on multi-monitor setups.
/// </summary>
public readonly struct PhysicalPoint : IEquatable<PhysicalPoint>
{
    public PhysicalPoint(double x, double y)
    {
        X = x;
        Y = y;
    }

    public double X { get; }

    public double Y { get; }

    public static PhysicalPoint Zero => new(0, 0);

    public PhysicalPoint Offset(double dx, double dy) => new(X + dx, Y + dy);

    public bool Equals(PhysicalPoint other) => X.Equals(other.X) && Y.Equals(other.Y);

    public override bool Equals(object? obj) => obj is PhysicalPoint other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(X, Y);

    public override string ToString() =>
        string.Format(CultureInfo.InvariantCulture, "({0:0.##}, {1:0.##})", X, Y);

    public static bool operator ==(PhysicalPoint left, PhysicalPoint right) => left.Equals(right);

    public static bool operator !=(PhysicalPoint left, PhysicalPoint right) => !left.Equals(right);
}

/// <summary>A rectangle in physical (device) pixels.</summary>
public readonly struct PhysicalRect : IEquatable<PhysicalRect>
{
    public PhysicalRect(double x, double y, double width, double height)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    public double X { get; }

    public double Y { get; }

    public double Width { get; }

    public double Height { get; }

    public double Right => X + Width;

    public double Bottom => Y + Height;

    public double CenterX => X + (Width / 2.0);

    public double CenterY => Y + (Height / 2.0);

    public bool IsEmpty => Width <= 0.0 || Height <= 0.0;

    public static PhysicalRect Empty => new(0, 0, 0, 0);

    public bool Contains(PhysicalPoint point) =>
        point.X >= X && point.X <= Right && point.Y >= Y && point.Y <= Bottom;

    public PhysicalRect Offset(double dx, double dy) => new(X + dx, Y + dy, Width, Height);

    public PhysicalRect Inflate(double dx, double dy) =>
        new(X - dx, Y - dy, Width + (2 * dx), Height + (2 * dy));

    public bool Equals(PhysicalRect other) =>
        X.Equals(other.X) && Y.Equals(other.Y) && Width.Equals(other.Width) && Height.Equals(other.Height);

    public override bool Equals(object? obj) => obj is PhysicalRect other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(X, Y, Width, Height);

    public override string ToString() => string.Format(
        CultureInfo.InvariantCulture,
        "x={0:0.##} y={1:0.##} w={2:0.##} h={3:0.##}",
        X,
        Y,
        Width,
        Height);

    public static bool operator ==(PhysicalRect left, PhysicalRect right) => left.Equals(right);

    public static bool operator !=(PhysicalRect left, PhysicalRect right) => !left.Equals(right);
}
