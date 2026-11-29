using WindowBouncer.Win32;

namespace WindowBouncer.Core;

/// <summary>
/// The physics world: a small set of kinetic windows plus the static windows they can hit.
/// <para>
/// Motion model: <c>dv/dt = -k * v</c> (air drag), integrated exactly as <c>v *= exp(-k * dt)</c>.
/// Collision model: axis-aligned penetration is resolved along the axis of least penetration;
/// the normal velocity component is solved as a one dimensional impact with coefficient of
/// restitution <c>e</c>. For two movable bodies this is
/// <c>v1' = ((m1 - e*m2)v1 + (1+e)m2*v2) / (m1+m2)</c>,
/// <c>v2' = ((m2 - e*m1)v2 + (1+e)m1*v1) / (m1+m2)</c>,
/// which conserves momentum always and mechanical energy when <c>e = 1</c>.
/// </para>
/// </summary>
public sealed class Simulation
{
    private const double PenetrationSlop = 0.5;

    private readonly WindowCache _cache = new();
    private readonly List<Body> _bodies = new(8);
    private readonly List<Body> _finished = new(8);
    private readonly List<IntPtr> _exclude = new(8);
    private volatile bool _clearRequested;

    public int ActiveCount => _bodies.Count;

    public void RequestClear() => _clearRequested = true;

    public void RefreshObstacles(double now, bool force = false)
    {
        _exclude.Clear();
        foreach (Body body in _bodies)
        {
            _exclude.Add(body.Hwnd);
        }

        _cache.Refresh(now, _exclude, force);
    }

    public void Launch(LaunchCandidate candidate, BouncerSettings settings, double now)
    {
        if (FindBody(candidate.Hwnd, null) is not null)
        {
            return;
        }

        if (candidate.Rect.Width <= 0 || candidate.Rect.Height <= 0)
        {
            return;
        }

        Vec2 velocity = candidate.Velocity.ClampedTo(settings.MaxSpeed);
        _bodies.Add(new Body(candidate.Hwnd, candidate.Rect, velocity, MassOf(candidate.Rect)));
        RefreshObstacles(now, force: true);
    }

    public void Kill(IntPtr hwnd)
    {
        Body? body = FindBody(hwnd, null);
        if (body is null)
        {
            return;
        }

        body.Velocity = Vec2.Zero;
        body.Settled = true;
        _bodies.Remove(body);
        _finished.Add(body);
    }

    public void Step(double dt, BouncerSettings settings, double now)
    {
        if (_clearRequested)
        {
            _clearRequested = false;
            _bodies.Clear();
        }

        for (int i = _bodies.Count - 1; i >= 0; i--)
        {
            if (!NativeMethods.IsWindow(_bodies[i].Hwnd))
            {
                _bodies.RemoveAt(i);
            }
        }

        if (_bodies.Count == 0)
        {
            _finished.Clear();
            RefreshObstacles(now);
            return;
        }

        RefreshObstacles(now);
        RectD bounds = _cache.Bounds;

        // The body list may grow while stepping (a hit window becomes kinetic), hence the live count.
        for (int i = 0; i < _bodies.Count; i++)
        {
            Body body = _bodies[i];
            if (!body.Settled)
            {
                StepBody(body, bounds, settings, dt);
            }
        }

        for (int i = _bodies.Count - 1; i >= 0; i--)
        {
            Body body = _bodies[i];
            if (body.Settled || body.Velocity.Length < settings.StopSpeed ||
                body.FlightSeconds > settings.MaxFlightSeconds)
            {
                body.Velocity = Vec2.Zero;
                body.Settled = true;
                _bodies.RemoveAt(i);
                _finished.Add(body);
            }
        }
    }

    /// <summary>Pushes the integrated positions to the window manager (one move per changed window).</summary>
    public void Apply()
    {
        foreach (Body body in _bodies)
        {
            ApplyPosition(body);
        }

        foreach (Body body in _finished)
        {
            ApplyPosition(body);
        }

        _finished.Clear();
    }

    private static void ApplyPosition(Body body)
    {
        int x = (int)Math.Round(body.Rect.Left);
        int y = (int)Math.Round(body.Rect.Top);
        if (x == body.AppliedX && y == body.AppliedY)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            body.Hwnd,
            IntPtr.Zero,
            x,
            y,
            0,
            0,
            NativeMethods.SWP_NOSIZE |
            NativeMethods.SWP_NOZORDER |
            NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_NOSENDCHANGING |
            NativeMethods.SWP_ASYNCWINDOWPOS);

        body.AppliedX = x;
        body.AppliedY = y;
    }

    private void StepBody(Body body, RectD bounds, BouncerSettings settings, double dt)
    {
        body.FlightSeconds += dt;
        body.Velocity = body.Velocity.ClampedTo(settings.MaxSpeed);

        double drag = Math.Max(0, settings.AirDragPerSecond);
        body.Velocity *= Math.Exp(-drag * dt);

        // Sub-stepping keeps fast windows from tunnelling through thin windows.
        double travel = body.Velocity.Length * dt;
        int substeps = travel > 4.0 ? Math.Min(12, (int)Math.Ceiling(travel / 4.0)) : 1;
        double h = dt / substeps;

        for (int step = 0; step < substeps; step++)
        {
            body.Rect = body.Rect.Offset(body.Velocity.X * h, body.Velocity.Y * h);
            body.Velocity *= Math.Exp(-drag * h);
            ResolveWalls(body, bounds, settings);
            ResolveObstacles(body, settings);
        }
    }

    private static void ResolveWalls(Body body, RectD bounds, BouncerSettings settings)
    {
        if (body.Rect.Width > bounds.Width || body.Rect.Height > bounds.Height)
        {
            return;
        }

        double e = Math.Clamp(settings.Restitution, 0, 1);

        if (body.Rect.Left < bounds.Left)
        {
            body.Rect = body.Rect.Offset(bounds.Left - body.Rect.Left, 0);
            if (body.Velocity.X < 0)
            {
                body.Velocity = new Vec2(-body.Velocity.X * e, body.Velocity.Y);
            }
        }
        else if (body.Rect.Right > bounds.Right)
        {
            body.Rect = body.Rect.Offset(bounds.Right - body.Rect.Right, 0);
            if (body.Velocity.X > 0)
            {
                body.Velocity = new Vec2(-body.Velocity.X * e, body.Velocity.Y);
            }
        }

        if (body.Rect.Top < bounds.Top)
        {
            body.Rect = body.Rect.Offset(0, bounds.Top - body.Rect.Top);
            if (body.Velocity.Y < 0)
            {
                body.Velocity = new Vec2(body.Velocity.X, -body.Velocity.Y * e);
            }
        }
        else if (body.Rect.Bottom > bounds.Bottom)
        {
            body.Rect = body.Rect.Offset(0, bounds.Bottom - body.Rect.Bottom);
            if (body.Velocity.Y > 0)
            {
                body.Velocity = new Vec2(body.Velocity.X, -body.Velocity.Y * e);
            }
        }
    }

    private void ResolveObstacles(Body body, BouncerSettings settings)
    {
        foreach (Obstacle obstacle in _cache.Obstacles)
        {
            if (!body.Rect.Intersects(obstacle.Rect))
            {
                continue;
            }

            Body? other = FindBody(obstacle.Hwnd, body);
            if (other is null && settings.Mode == CollisionMode.TwoBody)
            {
                // The hit window becomes kinetic: mass proportional to its area.
                other = new Body(obstacle.Hwnd, obstacle.Rect, Vec2.Zero, MassOf(obstacle.Rect));
                _bodies.Add(other);
            }

            ResolveCollision(body, obstacle.Rect, other, settings);
        }

        for (int i = 0; i < _bodies.Count; i++)
        {
            Body other = _bodies[i];
            if (ReferenceEquals(other, body) || !body.Rect.Intersects(other.Rect))
            {
                continue;
            }

            ResolveCollision(body, other.Rect, other, settings);
        }
    }

    /// <summary>
    /// Resolves one overlap along the axis of least penetration. <paramref name="other"/> is null
    /// when the obstacle is treated as an immovable wall.
    /// </summary>
    private static void ResolveCollision(Body body, RectD obstacle, Body? other, BouncerSettings settings)
    {
        double penLeft = body.Rect.Right - obstacle.Left;
        double penRight = obstacle.Right - body.Rect.Left;
        double penTop = body.Rect.Bottom - obstacle.Top;
        double penBottom = obstacle.Bottom - body.Rect.Top;

        if (penLeft <= 0 || penRight <= 0 || penTop <= 0 || penBottom <= 0)
        {
            return;
        }

        double penX = Math.Min(penLeft, penRight);
        double penY = Math.Min(penTop, penBottom);

        Vec2 normal;
        double penetration;
        if (penX <= penY)
        {
            normal = penLeft <= penRight ? new Vec2(-1, 0) : new Vec2(1, 0);
            penetration = penX;
        }
        else
        {
            normal = penTop <= penBottom ? new Vec2(0, -1) : new Vec2(0, 1);
            penetration = penY;
        }

        // Positional correction: separate the two rectangles along the impact normal.
        body.Rect = body.Rect.Offset(
            normal.X * (penetration + PenetrationSlop),
            normal.Y * (penetration + PenetrationSlop));

        double vn1 = body.Velocity.Dot(normal);
        Vec2 tangent1 = body.Velocity - normal * vn1;

        if (vn1 >= 0)
        {
            // Already separating, only the overlap needed fixing.
            return;
        }

        double e = Math.Clamp(settings.Restitution, 0, 1);
        double friction = Math.Clamp(settings.CollisionFriction, 0, 1);
        tangent1 *= 1 - friction;

        double newVn1;
        if (other is null)
        {
            // Infinite mass: pure reflection with restitution.
            newVn1 = -e * vn1;
        }
        else
        {
            double vn2 = other.Velocity.Dot(normal);
            Vec2 tangent2 = (other.Velocity - normal * vn2) * (1 - friction);

            double m1 = Math.Max(1e-3, body.Mass);
            double m2 = Math.Max(1e-3, other.Mass);
            newVn1 = ((m1 - e * m2) * vn1 + (1 + e) * m2 * vn2) / (m1 + m2);
            double newVn2 = ((m2 - e * m1) * vn2 + (1 + e) * m1 * vn1) / (m1 + m2);

            other.Velocity = tangent2 + normal * newVn2;
        }

        body.Velocity = tangent1 + normal * newVn1;
    }

    private Body? FindBody(IntPtr hwnd, Body? except)
    {
        foreach (Body body in _bodies)
        {
            if (body.Hwnd == hwnd && !ReferenceEquals(body, except))
            {
                return body;
            }
        }

        return null;
    }

    private static double MassOf(RectD rect) => Math.Max(1.0, rect.Area);
}
