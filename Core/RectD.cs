namespace WindowBouncer.Core;

/// <summary>
/// Axis-aligned rectangle in physical screen pixels. All physics runs in sub-pixel precision
/// and the result is rounded only when the window is actually repositioned.
/// </summary>
public struct RectD
{
    public RectD(double left, double top, double right, double bottom)
    {
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
    }

    public double Left { get; set; }

    public double Top { get; set; }

    public double Right { get; set; }

    public double Bottom { get; set; }

    public double Width => Right - Left;

    public double Height => Bottom - Top;

    public double Area => Math.Max(0, Width) * Math.Max(0, Height);

    public static RectD FromLtrb(double left, double top, double right, double bottom) =>
        new(left, top, right, bottom);

    public bool Intersects(RectD other) =>
        Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;

    public RectD Offset(double dx, double dy) =>
        new(Left + dx, Top + dy, Right + dx, Bottom + dy);

    public RectD WithPosition(double left, double top) =>
        new(left, top, left + Width, top + Height);

    public RectD Rounded() =>
        new(Math.Round(Left), Math.Round(Top),
            Math.Round(Left) + Math.Round(Width), Math.Round(Top) + Math.Round(Height));

    public override string ToString() =>
        $"[{Left:0.0}, {Top:0.0}, {Width:0.0} x {Height:0.0}]";
}
