namespace WindowBouncer.Core;

/// <summary>
/// Two-dimensional vector used for window positions (pixels) and velocities (pixels per second).
/// </summary>
public readonly struct Vec2
{
    public Vec2(double x, double y)
    {
        X = x;
        Y = y;
    }

    public double X { get; }

    public double Y { get; }

    public static Vec2 Zero => new(0, 0);

    public double Length => Math.Sqrt(X * X + Y * Y);

    public Vec2 Normalized
    {
        get
        {
            double length = Length;
            return length <= 1e-9 ? Zero : new Vec2(X / length, Y / length);
        }
    }

    public double Dot(Vec2 other) => X * other.X + Y * other.Y;

    public Vec2 ClampedTo(double maxLength)
    {
        double length = Length;
        if (length <= maxLength || length <= 1e-9)
        {
            return this;
        }

        double scale = maxLength / length;
        return new Vec2(X * scale, Y * scale);
    }

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);

    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);

    public static Vec2 operator *(Vec2 v, double scale) => new(v.X * scale, v.Y * scale);

    public static Vec2 operator -(Vec2 v) => new(-v.X, -v.Y);

    public override string ToString() => $"({X:0.0}, {Y:0.0})";
}
