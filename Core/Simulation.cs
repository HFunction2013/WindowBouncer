using WindowBouncer.Win32;

namespace WindowBouncer.Core;

/// <summary>
/// The physics world: a small set of kinetic windows plus the static windows they can hit.
/// <para>
/// Motion model: <c>dv/dt = a - k * v</c>, where <c>a</c> is the gravity pull along
/// <see cref="BouncerSettings.GravityDirectionDegrees"/> and <c>k</c> the air drag. The equation is
/// integrated exactly each substep, so neither the decay nor the gravity fall depends on the tick
/// rate. <c>k = infinity</c> extinguishes every velocity immediately.
/// </para>
/// <para>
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
/// the screen edges are resolved last so a window can never be pushed outside the desktop. With
/// <see cref="BouncerSettings.ScreenPortal"/> the desktop edges wrap around instead of reflecting.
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
            if (HasSettled(body, settings))
            {
                body.Velocity = Vec2.Zero;
                body.Settled = true;
                _bodies.RemoveAt(i);
                _finished.Add(body);
            }
        }
    }

    /// <summary>Pushes the integrated positions to the window manager (one move per changed window).</summary>
    public void Apply(BouncerSettings settings)
    {
        RectD bounds = _cache.Bounds;

        foreach (Body body in _bodies)
        {
            ApplyPosition(body, bounds, settings.ScreenPortal);
        }

        foreach (Body body in _finished)
        {
            ApplyPosition(body, bounds, settings.ScreenPortal);
        }

        _finished.Clear();
    }

    private static void ApplyPosition(Body body, RectD bounds, bool portal)
    {
        if (!NativeMethods.IsWindow(body.Hwnd))
        {
            return;
        }

        int x = (int)Math.Round(body.Rect.Left);
        int y = (int)Math.Round(body.Rect.Top);

        // Hard guarantee: in wall mode a window is never parked outside the virtual desktop.
        // ScreenPortal needs positions beyond the edges (the window is on its way through the
        // seam), so it skips the clamp unless the window is wider or taller than the whole
        // desktop and therefore cannot wrap along that axis.
        if (!portal || body.Rect.Width > bounds.Width)
        {
            int minX = (int)bounds.Left;
            int maxX = Math.Max(minX, (int)(bounds.Right - body.Rect.Width));
            x = Math.Clamp(x, minX, maxX);
        }

        if (!portal || body.Rect.Height > bounds.Height)
        {
            int minY = (int)bounds.Top;
            int maxY = Math.Max(minY, (int)(bounds.Bottom - body.Rect.Height));
            y = Math.Clamp(y, minY, maxY);
        }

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
        body.InContact = false;
        body.Velocity = body.Velocity.ClampedTo(settings.MaxSpeed);

        double drag = Math.Max(0, settings.AirDragPerSecond);
        if (double.IsPositiveInfinity(drag))
        {
            // Infinite drag extinguishes every velocity at once, gravity's pull included.
            body.Velocity = Vec2.Zero;
            return;
        }

        Vec2 accel = GravityAcceleration(settings);

        // Sub-stepping keeps fast windows from tunnelling through thin ones. Gravity adds to the
        // distance a window can cover in this frame, so it counts towards the estimate.
        double travel = (body.Velocity.Length + accel.Length * dt) * dt;
        int substeps = travel > 4.0 ? Math.Min(12, (int)Math.Ceiling(travel / 4.0)) : 1;
        double h = dt / substeps;

        for (int step = 0; step < substeps; step++)
        {
            Integrate(body, accel, drag, h, settings.MaxSpeed);

            // Obstacles first, edges last: the edges have the final say about the position.
            ResolveObstacles(body, settings);
            ResolveWalls(body, bounds, settings);
        }
    }

    /// <summary>Gravity pull in screen coordinates (the Y axis points down).</summary>
    private static Vec2 GravityAcceleration(BouncerSettings settings)
    {
        double g = settings.Gravity;
        if (g <= 0 || double.IsNaN(g))
        {
            return Vec2.Zero;
        }

        double radians = settings.GravityDirectionDegrees * (Math.PI / 180.0);
        return new Vec2(Math.Cos(radians) * g, -Math.Sin(radians) * g);
    }

    /// <summary>
    /// Advances one substep of <c>dv/dt = a - k*v</c> exactly. With <c>k = 0</c> the constant
    /// acceleration closed form is used; otherwise the damped solution is used. Tiny <c>k*h</c>
    /// switches to a Taylor expansion so that <c>1 - exp(-k*h)</c> does not cancel to zero.
    /// </summary>
    private static void Integrate(Body body, Vec2 accel, double drag, double h, double maxSpeed)
    {
        if (drag <= 0.0)
        {
            body.Rect = body.Rect.Offset(
                body.Velocity.X * h + accel.X * 0.5 * h * h,
                body.Velocity.Y * h + accel.Y * 0.5 * h * h);
            body.Velocity = (body.Velocity + accel * h).ClampedTo(maxSpeed);
            return;
        }

        double x = drag * h;
        double decay;
        double aFactor; // (1 - exp(-k*h)) / k
        double bFactor; // (h - (1 - exp(-k*h)) / k) / k
        if (x < 1e-6)
        {
            decay = 1.0 - x + 0.5 * x * x - x * x * x / 6.0;
            aFactor = h * (1.0 - 0.5 * x + x * x / 6.0);
            bFactor = h * h * (0.5 - x / 6.0);
        }
        else
        {
            decay = Math.Exp(-x);
            double oneMinusDecay = 1.0 - decay;
            aFactor = oneMinusDecay / drag;
            bFactor = (h - aFactor) / drag;
        }

        body.Rect = body.Rect.Offset(
            body.Velocity.X * aFactor + accel.X * bFactor,
            body.Velocity.Y * aFactor + accel.Y * bFactor);
        body.Velocity = (body.Velocity * decay + accel * aFactor).ClampedTo(maxSpeed);
    }

    private static bool HasSettled(Body body, BouncerSettings settings)
    {
        if (body.Settled || body.FlightSeconds > settings.MaxFlightSeconds)
        {
            return true;
        }

        if (double.IsPositiveInfinity(settings.StopSpeed))
        {
            // Rest speed = infinity: every speed counts as at rest, so the window stops at once.
            return true;
        }

        if (body.Velocity.Length >= settings.StopSpeed)
        {
            return false;
        }

        // With gravity the speed passes through zero at the apex of a throw. A slow window is only
        // at rest when it is supported by a wall or another window; infinite drag stops at once.
        bool gravityActive = settings.Gravity > 0 && !double.IsPositiveInfinity(settings.AirDragPerSecond);
        return !gravityActive || body.InContact;
    }

    private static void ResolveWalls(Body body, RectD bounds, BouncerSettings settings)
    {
        if (settings.ScreenPortal)
        {
            WrapAroundDesktop(body, bounds);
            return;
        }

        double e = Math.Clamp(settings.Restitution, 0, 1);
        RectD monitor = ScreenMetrics.MonitorFor(body.Rect, bounds);

        if (body.Rect.Width <= monitor.Width)
        {
            if (body.Rect.Left < monitor.Left &&
                !ScreenMetrics.HasNeighbour(monitor, -1, 0, body.Rect))
            {
                body.Rect = body.Rect.Offset(monitor.Left - body.Rect.Left, 0);
                body.InContact = true;
                if (body.Velocity.X < 0)
                {
                    body.Velocity = new Vec2(-body.Velocity.X * e, body.Velocity.Y);
                }
            }
            else if (body.Rect.Right > monitor.Right &&
                     !ScreenMetrics.HasNeighbour(monitor, 1, 0, body.Rect))
            {
                body.Rect = body.Rect.Offset(monitor.Right - body.Rect.Right, 0);
                body.InContact = true;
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
                body.InContact = true;
                if (body.Velocity.Y < 0)
                {
                    body.Velocity = new Vec2(body.Velocity.X, -body.Velocity.Y * e);
                }
            }
            else if (body.Rect.Bottom > monitor.Bottom &&
                     !ScreenMetrics.HasNeighbour(monitor, 0, 1, body.Rect))
            {
                body.Rect = body.Rect.Offset(0, monitor.Bottom - body.Rect.Bottom);
                body.InContact = true;
                if (body.Velocity.Y > 0)
                {
                    body.Velocity = new Vec2(body.Velocity.X, -body.Velocity.Y * e);
                }
            }
        }

        // Last resort: even in exotic monitor layouts the window never leaves the desktop box.
        RectD clamped = ClampInto(body.Rect, bounds);
        if (Math.Abs(clamped.Left - body.Rect.Left) > 1e-9 || Math.Abs(clamped.Top - body.Rect.Top) > 1e-9)
        {
            body.InContact = true;
            body.Rect = clamped;
        }
    }

    /// <summary>
    /// ScreenPortal: the virtual desktop behaves like a torus. Once a window has completely left
    /// one edge it re-enters from the opposite edge with its velocity unchanged: no bounce, no
    /// energy loss. The window is allowed to straddle the seam on its way in and out.
    /// </summary>
    private static void WrapAroundDesktop(Body body, RectD bounds)
    {
        double dx = 0;
        double dy = 0;

        if (body.Rect.Width <= bounds.Width)
        {
            if (body.Rect.Left >= bounds.Right)
            {
                dx = -(bounds.Width + body.Rect.Width);
            }
            else if (body.Rect.Right <= bounds.Left)
            {
                dx = bounds.Width + body.Rect.Width;
            }
        }

        if (body.Rect.Height <= bounds.Height)
        {
            if (body.Rect.Top >= bounds.Bottom)
            {
                dy = -(bounds.Height + body.Rect.Height);
            }
            else if (body.Rect.Bottom <= bounds.Top)
            {
                dy = bounds.Height + body.Rect.Height;
            }
        }

        if (dx != 0 || dy != 0)
        {
            body.Rect = body.Rect.Offset(dx, dy);
        }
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

        // The windows touched: gravity can let a slow body settle on this support.
        body.InContact = true;
        if (other is not null)
        {
            other.InContact = true;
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
