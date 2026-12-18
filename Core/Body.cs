namespace WindowBouncer.Core;

/// <summary>
/// A window that is currently being integrated by the physics step.
/// </summary>
public sealed class Body
{
    public Body(IntPtr hwnd, RectD rect, Vec2 velocity, double mass)
    {
        Hwnd = hwnd;
        Rect = rect;
        Velocity = velocity;
        Mass = mass;
    }

    public IntPtr Hwnd { get; }

    public RectD Rect { get; set; }

    public Vec2 Velocity { get; set; }

    /// <summary>Mass estimate, proportional to the window area (arbitrary units).</summary>
    public double Mass { get; set; }

    public double FlightSeconds { get; set; }

    /// <summary>Last integer position pushed to the window manager (avoids redundant moves).</summary>
    public int AppliedX { get; set; } = int.MinValue;

    public int AppliedY { get; set; } = int.MinValue;

    public bool Settled { get; set; }

    /// <summary>
    /// True when the body touched a screen edge or another window during the current step.
    /// Gravity only lets a slow window settle while it is supported like this; otherwise a window
    /// hanging at the apex of a throw would freeze in mid-air.
    /// </summary>
    public bool InContact { get; set; }

    /// <summary>
    /// Windows this body was already overlapping when its flight started (for example a maximised
    /// window covering the desktop). They are not obstacles until the body has left them
    /// completely: a window cannot "hit" something it has been sitting on top of the whole time.
    /// </summary>
    public HashSet<IntPtr> Ignored { get; } = new(4);
}

/// <summary>Velocity observed at the moment the user released a dragged window.</summary>
public readonly record struct LaunchCandidate(IntPtr Hwnd, RectD Rect, Vec2 Velocity);
