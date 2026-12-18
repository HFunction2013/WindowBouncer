namespace WindowBouncer.Core;

/// <summary>
/// How a moving window reacts when it hits another window.
/// </summary>
public enum CollisionMode
{
    /// <summary>The other window behaves like an immovable wall (infinite mass).</summary>
    Immovable = 0,

    /// <summary>The other window is treated as a movable body whose mass is proportional to its area.</summary>
    TwoBody = 1,
}

/// <summary>
/// Tunable physics parameters. The units are physical screen pixels and seconds.
/// Most values may be set to positive infinity, which means "no limit" or "immediate" as documented
/// on each property.
/// </summary>
public sealed class BouncerSettings
{
    /// <summary>Largest gravity acceleration accepted (px/s^2); larger input is clamped to it.</summary>
    public const double MaxGravity = 1_000_000.0;

    /// <summary>Global on/off switch for the whole effect.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Air drag coefficient k in dv/dt = -k * v. Velocity decays as exp(-k * t),
    /// so k = 2.5 means the window loses ~92% of its speed every second.
    /// k = infinity extinguishes every velocity (and gravity's pull) immediately.
    /// </summary>
    public double AirDragPerSecond { get; set; } = 2.5;

    /// <summary>Coefficient of restitution e used for window/window and window/screen collisions.</summary>
    public double Restitution { get; set; } = 0.85;

    /// <summary>Tangential damping (0 = frictionless, 1 = tangential velocity fully lost).</summary>
    public double CollisionFriction { get; set; } = 0.0;

    /// <summary>Gravity acceleration in px/s^2 along <see cref="GravityDirectionDegrees"/>. 0 disables gravity.</summary>
    public double Gravity { get; set; } = 980.0;

    /// <summary>
    /// Direction gravity pulls in, in degrees: 0 = right, 90 = up, 180 = left, 270 = down.
    /// Angles grow counter-clockwise in the usual math convention; screen Y points down.
    /// </summary>
    public double GravityDirectionDegrees { get; set; } = 270.0;

    /// <summary>
    /// When set, a flying window that leaves the virtual desktop through one edge comes back in
    /// through the opposite edge with its velocity unchanged, instead of bouncing off the edge.
    /// </summary>
    public bool ScreenPortal { get; set; }

    /// <summary>Minimum release speed (px/s) that starts a glide. infinity means "never launch".</summary>
    public double LaunchSpeedThreshold { get; set; } = 140.0;

    /// <summary>Speed (px/s) below which the window is considered at rest. infinity stops at once.</summary>
    public double StopSpeed { get; set; } = 25.0;

    /// <summary>Hard cap for the velocity (px/s). infinity means no cap.</summary>
    public double MaxSpeed { get; set; } = 8000.0;

    /// <summary>Positioning stops after this many seconds even if the window still moves. infinity = forever.</summary>
    public double MaxFlightSeconds { get; set; } = 15.0;

    /// <summary>Collision model used for window-to-window impacts.</summary>
    public CollisionMode Mode { get; set; } = CollisionMode.TwoBody;

    /// <summary>
    /// Settings format version. Files written by older builds are discarded instead of honoured,
    /// because the defaults changed and stale values would silently keep the old behaviour.
    /// Fields added in a backwards compatible way keep this version: a file without them simply
    /// keeps the property initializer values.
    /// </summary>
    public int Version { get; set; } = 3;

    public BouncerSettings Clone() => (BouncerSettings)MemberwiseClone();

    /// <summary>Returns a copy with every value clamped into its supported range.</summary>
    public BouncerSettings Sanitized()
    {
        BouncerSettings copy = Clone();
        copy.AirDragPerSecond = ClampOr(AirDragPerSecond, 0, double.PositiveInfinity, 2.5);
        copy.Restitution = ClampOr(Restitution, 0, 1, 0.85);
        copy.CollisionFriction = ClampOr(CollisionFriction, 0, 1, 0.0);
        copy.Gravity = ClampOr(Gravity, 0, MaxGravity, 980.0);
        copy.GravityDirectionDegrees = NormalizeAngle(GravityDirectionDegrees, 270.0);
        copy.LaunchSpeedThreshold = ClampOr(LaunchSpeedThreshold, 10, double.PositiveInfinity, 140.0);
        copy.StopSpeed = ClampOr(StopSpeed, 2, Math.Max(2, copy.LaunchSpeedThreshold), 25.0);
        copy.MaxSpeed = ClampOr(MaxSpeed, 100, double.PositiveInfinity, 8000.0);
        copy.MaxFlightSeconds = ClampOr(MaxFlightSeconds, 0.5, double.PositiveInfinity, 15.0);
        copy.Mode = (CollisionMode)Math.Clamp((int)Mode, 0, 1);
        copy.Version = 3;
        return copy;
    }

    private static double ClampOr(double value, double min, double max, double fallback)
    {
        if (double.IsNaN(value))
        {
            value = fallback;
        }

        if (value < min)
        {
            return min;
        }

        if (value > max)
        {
            return max;
        }

        return value;
    }

    private static double NormalizeAngle(double degrees, double fallback)
    {
        if (double.IsNaN(degrees) || double.IsInfinity(degrees))
        {
            return fallback;
        }

        double normalized = degrees % 360.0;
        return normalized < 0 ? normalized + 360.0 : normalized;
    }
}