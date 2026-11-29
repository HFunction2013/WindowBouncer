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
/// </summary>
public sealed class BouncerSettings
{
    /// <summary>Global on/off switch for the whole effect.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Air drag coefficient k in dv/dt = -k * v. Velocity decays as exp(-k * t),
    /// so k = 2.5 means the window loses ~92% of its speed every second.
    /// </summary>
    public double AirDragPerSecond { get; set; } = 2.5;

    /// <summary>Coefficient of restitution e used for window/window and window/screen collisions.</summary>
    public double Restitution { get; set; } = 0.85;

    /// <summary>Tangential damping (0 = frictionless, 1 = tangential velocity fully lost).</summary>
    public double CollisionFriction { get; set; } = 0.0;

    /// <summary>Minimum release speed (px/s) that starts a glide.</summary>
    public double LaunchSpeedThreshold { get; set; } = 140.0;

    /// <summary>Speed (px/s) below which the window is considered at rest.</summary>
    public double StopSpeed { get; set; } = 25.0;

    /// <summary>Hard cap for the launch speed (px/s).</summary>
    public double MaxSpeed { get; set; } = 8000.0;

    /// <summary>Positioning stops after this many seconds even if the window still moves.</summary>
    public double MaxFlightSeconds { get; set; } = 15.0;

    /// <summary>Collision model used for window-to-window impacts.</summary>
    public CollisionMode Mode { get; set; } = CollisionMode.TwoBody;

    /// <summary>
    /// Settings format version. Files written by older builds are discarded instead of honoured,
    /// because the defaults changed and stale values would silently keep the old behaviour.
    /// </summary>
    public int Version { get; set; } = 3;

    public BouncerSettings Clone() => (BouncerSettings)MemberwiseClone();

    /// <summary>Returns a copy with every value clamped into its supported range.</summary>
    public BouncerSettings Sanitized()
    {
        BouncerSettings copy = Clone();
        copy.AirDragPerSecond = Math.Clamp(AirDragPerSecond, 0, 60);
        copy.Restitution = Math.Clamp(Restitution, 0, 1);
        copy.CollisionFriction = Math.Clamp(CollisionFriction, 0, 1);
        copy.LaunchSpeedThreshold = Math.Clamp(LaunchSpeedThreshold, 10, 3000);
        copy.StopSpeed = Math.Clamp(StopSpeed, 2, Math.Max(2, copy.LaunchSpeedThreshold));
        copy.MaxSpeed = Math.Clamp(MaxSpeed, 100, 30000);
        copy.MaxFlightSeconds = Math.Clamp(MaxFlightSeconds, 0.5, 60);
        copy.Mode = (CollisionMode)Math.Clamp((int)Mode, 0, 1);
        copy.Version = 3;
        return copy;
    }
}
