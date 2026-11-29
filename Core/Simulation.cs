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
/// <para>
/// Two rules keep the world stable: a body never collides with a window it was already overlapping
/// when its flight started (otherwise a maximised window behind it would throw it off screen), and
/// the screen edges are resolved last so a window can never be pushed outside the desktop.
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

        double interval = _bodies.Count > 0 ? WindowCache.ActiveRefreshSeconds : WindowCache.IdleRefreshSeconds;
        _cache.Refresh(now, _exclude, force, interval);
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

        // Fresh obstacle picture before seeding the ignore set.
        RefreshObstacles(now, force: true);

        Vec2 velocity = candidate.Velocity.ClampedTo(settings.MaxSpeed);
        Body body = new(candidate.Hwnd, candidate.Rect, velocity, MassOf(candidate.Rect));

        foreach (Obstacle obstacle in _cache.Obstacles)
        {
            if (obstacle.Hwnd != body.Hwnd && body.Rect.Intersects(obstacle.Rect))
            {
                body.Ignored.Add(obstacle.Hwnd);
            }
        }

        _bodies.Add(body);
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
            _finished.Clear();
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
        RectD bounds = _cache.Bounds;

        foreach (Body body in _bodies)
        {
            ApplyPosition(body, bounds);
        }

        foreach (Body body in _finished)
        {
            ApplyPosition(body, bounds);
        }

        _finished.Clear();
    }

    private static void ApplyPosition(Body body, RectD bounds)
    {
        if (!NativeMethods.IsWindow(body.Hwnd))
        {
            return;
        }

        int x = (int)Math.Round(body.Rect.Left);
        int y = (int)Math.Round(body.Rect.Top);

        // Hard guarantee: a window is never parked outside the virtual desktop.
        int minX = (int)bounds.Left;
        int minY = (int)bounds.Top;
        int maxX = Math.Max(minX, (int)(bounds.Right - body.Rect.Width));
        int maxY = Math.Max(minY, (int)(bounds.Bottom - body.Rect.Height));
        x = Math.Clamp(x, minX, maxX);
        y = Math.Clamp(y, minY, maxY);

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

            // Obstacles first, desktop edges last: the edges have the final say about the position.
            ResolveObstacles(body, settings);
            ResolveWalls(body, bounds, settings);
        }
    }

    private static void ResolveWalls(Body body, RectD bounds, BouncerSettings settings)
    {
        double e = Math.Clamp(settings.Restitution, 0, 1);
        RectD monitor = ScreenMetrics.MonitorFor(body.Rect, bounds);

        if (body.Rect.Width <= monitor.Width)
        {
            if (body.Rect.Left < monitor.Left &&
                !ScreenMetrics.HasNeighbour(monitor, -1, 0, body.Rect))
            {
                body.Rect = body.Rect.Offset(monitor.Left - body.Rect.Left, 0);
                if (body.Velocity.X < 0)
                {
                    body.Velocity = new Vec2(-body.Velocity.X * e, body.Velocity.Y);
                }
            }
            else if (body.Rect.Right > monitor.Right &&
                     !ScreenMetrics.HasNeighbour(monitor, 1, 0, body.Rect))
            {
                body.Rect = body.Rect.Offset(monitor.Right - body.Rect.Right, 0);
                if (body.Velocity.X > 0)
                {
                    body.Velocity = new Vec2(-body.Velocity.X * e, body.Velocity.Y);
                }
            }
        }

        if (body.Rect.Height <= monitor.Height)
        {
            if (body.Rect.Top < monitor.Top &&
                !ScreenMetrics.HasNeighbour(monitor, 0, -1, body.Rect))
            {
                body.Rect = body.Rect.Offset(0, monitor.Top - body.Rect.Top);
                if (body.Velocity.Y < 0)
                {
                    body.Velocity = new Vec2(body.Velocity.X, -body.Velocity.Y * e);
                }
            }
            else if (body.Rect.Bottom > monitor.Bottom &&
                     !ScreenMetrics.HasNeighbour(monitor, 0, 1, body.Rect))
            {
                body.Rect = body.Rect.Offset(0, monitor.Bottom - body.Rect.Bottom);
                if (body.Velocity.Y > 0)
                {
                    body.Velocity = new Vec2(body.Velocity.X, -body.Velocity.Y * e);
                }
            }
        }

        // Last resort: even in exotic monitor layouts the window never leaves the desktop box.
        body.Rect = ClampInto(body.Rect, bounds);
    }

    private static RectD ClampInto(RectD rect, RectD bounds)
    {
        double left = rect.Left;
        double top = rect.Top;

        if (rect.Width <= bounds.Width)
        {
            left = Math.Clamp(left, bounds.Left, bounds.Right - rect.Width);
        }

        if (rect.Height <= bounds.Height)
        {
            top = Math.Clamp(top, bounds.Top, bounds.Bottom - rect.Height);
        }

        return rect.WithPosition(left, top);
    }

    private void ResolveObstacles(Body body, BouncerSettings settings)
    {
        foreach (Obstacle obstacle in _cache.Obstacles)
        {
            if (obstacle.Hwnd == body.Hwnd)
            {
                continue;
            }

            if (body.Ignored.Count > 0 && body.Ignored.Contains(obstacle.Hwnd))
            {
                // Has the body left the window it started inside? Then it becomes solid again.
                if (!body.Rect.Intersects(obstacle.Rect))
                {
                    body.Ignored.Remove(obstacle.Hwnd);
                }

                continue;
            }

            if (!body.Rect.Intersects(obstacle.Rect))
            {
                continue;
            }

            if (FindBody(obstacle.Hwnd, body) is not null)
            {
                // Already kinetic: the body/body pass below uses its live rectangle.
                continue;
            }

            Body? other = null;
            if (settings.Mode == CollisionMode.TwoBody && obstacle.Movable)
            {
                other = Promote(obstacle);
            }

            ResolveCollision(body, obstacle.Rect, other, settings);
        }

        for (int i = 0; i < _bodies.Count; i++)
        {
            Body other = _bodies[i];
            if (ReferenceEquals(other, body))
            {
                continue;
            }

            if (other.Ignored.Contains(body.Hwnd))
            {
                continue;
            }

            if (!body.Rect.Intersects(other.Rect))
            {
                continue;
            }

            ResolveCollision(body, other.Rect, other, settings);
        }
    }

    /// <summary>
    /// Turns a hit window into a body. Only ordinary application windows reach this point (see
    /// <see cref="Obstacle.Movable"/>), so dialogs, maximised windows and shell chrome are never
    /// repositioned behind the user's back.
    /// </summary>
    private Body? Promote(Obstacle obstacle)
    {
        if (!NativeMethods.IsWindow(obstacle.Hwnd) || NativeMethods.IsZoomed(obstacle.Hwnd))
        {
            return null;
        }

        Body body = new(obstacle.Hwnd, obstacle.Rect, Vec2.Zero, MassOf(obstacle.Rect));

        // Everything it already overlaps stays intangible, exactly like for a launched window.
        foreach (Obstacle other in _cache.Obstacles)
        {
            if (other.Hwnd != obstacle.Hwnd && body.Rect.Intersects(other.Rect))
            {
                body.Ignored.Add(other.Hwnd);
            }
        }

        body.AppliedX = (int)Math.Round(obstacle.Rect.Left);
        body.AppliedY = (int)Math.Round(obstacle.Rect.Top);
        _bodies.Add(body);
        return body;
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

        // Positional correction along the impact normal.
        double separation = penetration + PenetrationSlop;
        if (other is null)
        {
            body.Rect = body.Rect.Offset(normal.X * separation, normal.Y * separation);
        }
        else
        {
            double half = separation * 0.5;
            body.Rect = body.Rect.Offset(normal.X * half, normal.Y * half);
            other.Rect = other.Rect.Offset(-normal.X * half, -normal.Y * half);
        }

        double vn1 = body.Velocity.Dot(normal);
        Vec2 tangent1 = body.Velocity - normal * vn1;

        double e = Math.Clamp(settings.Restitution, 0, 1);
        double friction = Math.Clamp(settings.CollisionFriction, 0, 1);

        double newVn1;
        if (other is null)
        {
            if (vn1 >= 0)
            {
                // Already separating: only the overlap needed fixing.
                return;
            }

            // Infinite mass: pure reflection with restitution.
            newVn1 = -e * vn1;
        }
        else
        {
            double vn2 = other.Velocity.Dot(normal);
            if (vn1 - vn2 >= 0)
            {
                // The two windows are already moving apart.
                return;
            }

            Vec2 tangent2 = (other.Velocity - normal * vn2) * (1 - friction);
            tangent1 *= 1 - friction;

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
