namespace WindowBouncer.Core;

/// <summary>
/// A window that is integrated by the physics step. Every visible ordinary application window is
/// a body: gravity acts on all of them, not only on the window the user just dragged.
/// </summary>
public sealed class Body
{
    public Body(IntPtr hwnd, RectD rect, Vec2 velocity, double mass)
    {
        Hwnd = hwnd;
        Rect = rect;
        PrevRect = rect;
        Velocity = velocity;
        Mass = mass;
    }

    public IntPtr Hwnd { get; }

    public RectD Rect { get; set; }

    /// <summary>
    /// The rectangle before the current (sub)step. A collision is only resolved when the two
    /// rectangles were disjoint at that time; windows that already overlap pass through each
    /// other until they have separated, and can collide again afterwards.
    /// </summary>
    public RectD PrevRect { get; set; }

    public Vec2 Velocity { get; set; }

    /// <summary>Mass estimate, proportional to the window area (arbitrary units).</summary>
    public double Mass { get; set; }

    /// <summary>Seconds since the body was last launched, used by the max flight time setting.</summary>
    public double FlightSeconds { get; set; }

    /// <summary>
    /// How long the body has been continuously at rest. Only a body that has been still for a
    /// while is compared against the real window position: a moving window is allowed to lag
    /// behind its simulated rectangle because SetWindowPos is asynchronous.
    /// </summary>
    public double RestSeconds { get; set; }

    /// <summary>Last integer position pushed to the window manager (avoids redundant moves).</summary>
    public int AppliedX { get; set; } = int.MinValue;

    public int AppliedY { get; set; } = int.MinValue;

    /// <summary>
    /// True when the body touched a screen edge or another window during the current step.
    /// Gravity only lets a slow window rest while it is supported like this; otherwise a window
    /// hanging at the apex of a throw would freeze in mid-air.
    /// </summary>
    public bool InContact { get; set; }
}

/// <summary>Velocity observed at the moment the user released a dragged window.</summary>
public readonly record struct LaunchCandidate(IntPtr Hwnd, RectD Rect, Vec2 Velocity);