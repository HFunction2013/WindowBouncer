using WindowBouncer.Win32;

namespace WindowBouncer.Core;

/// <summary>
/// The physics world: every visible ordinary application window is a persistent body; maximised,
/// topmost, owned and fixed-size windows plus shell chrome are static obstacles.
/// <para>
/// Motion model: <c>dv/dt = a - k * v</c>, where <c>a</c> is the gravity pull along
/// <see cref="BouncerSettings.GravityDirectionDegrees"/> and <c>k</c> the air drag. The equation is
/// integrated exactly each substep, so neither the decay nor the gravity fall depends on the tick
/// rate. <c>k = infinity</c> extinguishes every velocity immediately. Gravity acts on stationary
/// windows as well: a window that rests on another window falls again as soon as that support moves
/// away.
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
/// Collision rule: two rectangles only collide when they did not intersect before the move
/// (previous step) and intersect now. Windows that already overlap - for example a window that was
/// launched while overlapping another one - pass through each other until they have separated,
/// and can collide normally afterwards. The screen edges are resolved last so a window can never be
/// pushed outside the desktop. With <see cref="BouncerSettings.ScreenPortal"/> the desktop edges
/// wrap around instead of reflecting.
/// </para>
/// </summary>
public sealed class Simulation
{
    /// <summary>
    /// Extra distance added to every positional correction. Kept at zero: a positive gap would let
    /// gravity accelerate a resting window into a fresh impact on every tick.
    /// </summary>
    private const double PenetrationSlop = 0.0;

    private const double MovingSpeedThreshold = 0.5;

    private readonly WindowCache _cache = new();
    private readonly List<Body> _bodies = new(32);
    private readonly List<IntPtr> _held = new(4);
    private readonly List<IntPtr> _exclude = new(4);
    private bool _forceRefresh = true;
    private bool _wasEnabled;

    /// <summary>Number of windows that are part of the simulation.</summary>
    public int BodyCount => _bodies.Count;

    /// <summary>Number of bodies that are currently moving.</summary>
    public int ActiveCount
    {
        get
        {
            int count = 0;
            foreach (Body body in _bodies)
            {
                if (body.Velocity.Length > MovingSpeedThreshold)
                {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>
    /// The user pressed the left button on this window: it is held by the user, so the simulation
    /// stops driving it until it is released.
    /// </summary>
    public void BeginDrag(IntPtr hwnd)
    {
        RemoveBody(hwnd);
        if (!_held.Contains(hwnd))
        {
            _held.Add(hwnd);
        }

        _forceRefresh = true;
    }

    /// <summary>The user released the window: it rejoins the simulation at its current rectangle, at rest.</summary>
    public void EndDrag(IntPtr hwnd)
    {
        _held.Remove(hwnd);
        AdoptWindow(hwnd);
        _forceRefresh = true;
    }

    /// <summary>Gives a released window the measured release velocity.</summary>
    public void Launch(LaunchCandidate candidate, BouncerSettings settings, double now)
    {
        _held.Remove(candidate.Hwnd);
        _forceRefresh = true;

        if (candidate.Rect.Width <= 0 || candidate.Rect.Height <= 0 || !NativeMethods.IsWindow(candidate.Hwnd))
        {
            return;
        }

        Body? body = FindBody(candidate.Hwnd);
        if (body is null)
        {
            body = new Body(candidate.Hwnd, candidate.Rect, Vec2.Zero, MassOf(candidate.Rect));
            _bodies.Add(body);
        }

        body.Rect = candidate.Rect;
        body.PrevRect = candidate.Rect;
        body.Mass = MassOf(candidate.Rect);
        body.Velocity = candidate.Velocity.ClampedTo(settings.MaxSpeed);
        body.FlightSeconds = 0;
        body.RestSeconds = 0;
        body.InContact = false;
        body.AppliedX = (int)Math.Round(candidate.Rect.Left);
        body.AppliedY = (int)Math.Round(candidate.Rect.Top);
    }

    public void Step(double dt, BouncerSettings settings, double now)
    {
        for (int i = _held.Count - 1; i >= 0; i--)
        {
            if (!NativeMethods.IsWindow(_held[i]))
            {
                _held.RemoveAt(i);
            }
        }

        if (!settings.Enabled)
        {
            // Effect switched off: stop touching the windows; they stay where they are.
            _bodies.Clear();
            _wasEnabled = false;
            RefreshObstacles(now, force: _forceRefresh, active: false);
            _forceRefresh = false;
            return;
        }

        if (!_wasEnabled)
        {
            _wasEnabled = true;
            _forceRefresh = true;
        }

        RefreshObstacles(now, force: _forceRefresh, active: settings.Gravity > 0 || AnyBodyMoving());
        _forceRefresh = false;

        SyncBodies();

        if (_bodies.Count == 0)
        {
            return;
        }

        RectD bounds = _cache.Bounds;

        // Previous-frame rectangle for every pair check at the start of the tick.
        foreach (Body body in _bodies)
        {
            body.PrevRect = body.Rect;
        }

        for (int i = 0; i < _bodies.Count; i++)
        {
            StepBody(_bodies[i], bounds, settings, dt);
        }
    }

    /// <summary>Pushes the integrated positions to the window manager (one move per changed window).</summary>
    public void Apply(BouncerSettings settings)
    {
        if (!settings.Enabled)
        {
            return;
        }

        RectD bounds = _cache.Bounds;
        foreach (Body body in _bodies)
        {
            ApplyPosition(body, bounds, settings.ScreenPortal);
        }
    }

    private bool AnyBodyMoving()
    {
        foreach (Body body in _bodies)
        {
            if (body.Velocity.Length > MovingSpeedThreshold)
            {
                return true;
            }
        }

        return false;
    }

    private void RefreshObstacles(double now, bool force, bool active)
    {
        _exclude.Clear();
        foreach (IntPtr hwnd in _held)
        {
            _exclude.Add(hwnd);
        }

        double interval = active ? WindowCache.ActiveRefreshSeconds : WindowCache.IdleRefreshSeconds;
        _cache.Refresh(now, _exclude, force, interval);
    }

    /// <summary>
    /// Keeps the body list in sync with the window snapshot: new ordinary windows join the
    /// simulation at rest, vanished or no-longer-ordinary windows leave it, and external moves or
    /// resizes (done by the application itself, snap animations, keyboard moves...) are adopted.
    /// </summary>
    private void SyncBodies()
    {
        for (int i = _bodies.Count - 1; i >= 0; i--)
        {
            Body body = _bodies[i];
            if (!NativeMethods.IsWindow(body.Hwnd))
            {
                _bodies.RemoveAt(i);
                continue;
            }

            bool found = false;
            bool movable = false;
            RectD actual = body.Rect;
            foreach (Obstacle obstacle in _cache.Obstacles)
            {
                if (obstacle.Hwnd == body.Hwnd)
                {
                    found = true;
                    movable = obstacle.Movable;
                    actual = obstacle.Rect;
                    break;
                }
            }

            if (!found || !movable)
            {
                _bodies.RemoveAt(i);
                continue;
            }

            SyncExternalChange(body, actual);
        }

        foreach (Obstacle obstacle in _cache.Obstacles)
        {
            if (!obstacle.Movable || FindBody(obstacle.Hwnd) is not null)
            {
                continue;
            }

            Body body = new(obstacle.Hwnd, obstacle.Rect, Vec2.Zero, MassOf(obstacle.Rect))
            {
                AppliedX = (int)Math.Round(obstacle.Rect.Left),
                AppliedY = (int)Math.Round(obstacle.Rect.Top),
            };
            body.PrevRect = obstacle.Rect;
            _bodies.Add(body);
        }
    }

    private static void SyncExternalChange(Body body, RectD actual)
    {
        // A resize never comes from the simulation (SetWindowPos keeps the size), so it is always
        // an external change. A move is only trusted once the body has been still for a while:
        // while it moves, the real window may legitimately lag behind SetWindowPos.
        bool resized = Math.Abs(actual.Width - body.Rect.Width) > 1.0 ||
                       Math.Abs(actual.Height - body.Rect.Height) > 1.0;
        const double PositionTolerance = 4.0;
        bool moved = body.RestSeconds >= 0.25 &&
                     (Math.Abs(actual.Left - body.Rect.Left) > PositionTolerance ||
                      Math.Abs(actual.Top - body.Rect.Top) > PositionTolerance);

        if (!resized && !moved)
        {
            return;
        }

        // Something else moved or resized the window. Follow it instead of fighting it; the new
        // rectangle counts as already occupied so the move itself is not treated as a collision.
        body.Rect = actual;
        body.PrevRect = actual;
        body.Mass = MassOf(actual);
        body.AppliedX = (int)Math.Round(actual.Left);
        body.AppliedY = (int)Math.Round(actual.Top);
        body.RestSeconds = 0;
        if (moved && !resized)
        {
            body.Velocity = Vec2.Zero;
        }
    }

    private void AdoptWindow(IntPtr hwnd)
    {
        if (!NativeMethods.IsWindow(hwnd) || !NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT rect))
        {
            return;
        }

        RectD actual = RectD.FromLtrb(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (actual.Width <= 0 || actual.Height <= 0)
        {
            return;
        }

        Body? body = FindBody(hwnd);
        if (body is null)
        {
            body = new Body(hwnd, actual, Vec2.Zero, MassOf(actual))
            {
                AppliedX = (int)Math.Round(actual.Left),
                AppliedY = (int)Math.Round(actual.Top),
            };
            body.PrevRect = actual;
            _bodies.Add(body);
            return;
        }

        body.Rect = actual;
        body.PrevRect = actual;
        body.Velocity = Vec2.Zero;
        body.Mass = MassOf(actual);
        body.FlightSeconds = 0;
        body.RestSeconds = 0;
        body.AppliedX = (int)Math.Round(actual.Left);
        body.AppliedY = (int)Math.Round(actual.Top);
    }

    private void RemoveBody(IntPtr hwnd)
    {
        for (int i = _bodies.Count - 1; i >= 0; i--)
        {
            if (_bodies[i].Hwnd == hwnd)
            {
                _bodies.RemoveAt(i);
            }
        }
    }

    private static void ApplyPosition(Body body, RectD bounds, bool portal)
    {
        if (!NativeMethods.IsWindow(body.Hwnd))
        {
            return;
        }

        double left = body.Rect.Left;
        double top = body.Rect.Top;
        if (!double.IsFinite(left) || !double.IsFinite(top))
        {
            // Recover from a non-finite state instead of casting NaN/infinity to int.
            left = bounds.Left;
            top = bounds.Top;
            body.Rect = body.Rect.WithPosition(left, top);
            body.Velocity = Vec2.Zero;
        }

        // Hard guarantee: in wall mode a window is never parked outside the virtual desktop.
        // ScreenPortal keeps positions bounded around the seam, and skips the clamp unless the
        // window is wider or taller than the whole desktop and therefore cannot wrap along that
        // axis. Clamp in double space before rounding so the int conversion can never overflow.
        if (!portal || body.Rect.Width > bounds.Width)
        {
            double minX = bounds.Left;
            double maxX = Math.Max(minX, bounds.Right - body.Rect.Width);
            left = Math.Clamp(left, minX, maxX);
        }

        if (!portal || body.Rect.Height > bounds.Height)
        {
            double minY = bounds.Top;
            double maxY = Math.Max(minY, bounds.Bottom - body.Rect.Height);
            top = Math.Clamp(top, minY, maxY);
        }

        int x = RoundToInt(left);
        int y = RoundToInt(top);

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

    /// <summary>Rounds to a window coordinate, saturating instead of overflowing the int range.</summary>
    private static int RoundToInt(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0;
        }

        double rounded = Math.Round(value);
        if (rounded <= int.MinValue)
        {
            return int.MinValue + 1;
        }

        if (rounded >= int.MaxValue)
        {
            return int.MaxValue - 1;
        }

        return (int)rounded;
    }

    private void StepBody(Body body, RectD bounds, BouncerSettings settings, double dt)
    {
        body.FlightSeconds += dt;
        if (body.FlightSeconds > settings.MaxFlightSeconds)
        {
            // The launch impulse has expired; gravity (if any) pulls the window again from rest.
            body.Velocity = Vec2.Zero;
            body.FlightSeconds = 0;
        }

        body.InContact = false;
        body.Velocity = body.Velocity.ClampedTo(settings.MaxSpeed);

        double drag = Math.Max(0, settings.AirDragPerSecond);
        if (double.IsPositiveInfinity(drag))
        {
            // Infinite drag extinguishes every velocity at once, gravity's pull included.
            body.Velocity = Vec2.Zero;
            body.FlightSeconds = 0;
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
            body.PrevRect = body.Rect;
            Integrate(body, accel, drag, h, settings.MaxSpeed);

            // Obstacles first, edges last: the edges have the final say about the position.
            ResolveObstacles(body, settings);
            ResolveWalls(body, bounds, settings);

            // A collision or reflection must never leave the velocity above the configured cap.
            body.Velocity = body.Velocity.ClampedTo(settings.MaxSpeed);
        }

        if (IsAtRest(body, settings))
        {
            body.Velocity = Vec2.Zero;
            body.FlightSeconds = 0;
            body.RestSeconds += dt;
        }
        else
        {
            body.RestSeconds = 0;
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

    private static bool IsAtRest(Body body, BouncerSettings settings)
    {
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
        double left = body.Rect.Left;
        double top = body.Rect.Top;
        bool changed = false;

        if (body.Rect.Width <= bounds.Width)
        {
            changed |= NormalizeAxis(ref left, bounds.Left - body.Rect.Width, bounds.Width + body.Rect.Width);
        }

        if (body.Rect.Height <= bounds.Height)
        {
            changed |= NormalizeAxis(ref top, bounds.Top - body.Rect.Height, bounds.Height + body.Rect.Height);
        }

        if (changed)
        {
            body.Rect = body.Rect.WithPosition(left, top);
        }
    }

    /// <summary>
    /// Maps an axis coordinate onto its torus period <c>[origin, origin + period)</c>. Using
    /// modulo instead of a single shift keeps the window bounded even when one frame moves it
    /// across several wrap periods (unlimited speed cap or a very long frame).
    /// </summary>
    private static bool NormalizeAxis(ref double value, double origin, double period)
    {
        if (!double.IsFinite(value) || !double.IsFinite(origin) || !double.IsFinite(period) || period <= 0)
        {
            return false;
        }

        double offset = value - origin;
        if (!double.IsFinite(offset))
        {
            return false;
        }

        double wrapped = offset % period;
        if (wrapped < 0)
        {
            wrapped += period;
        }

        if (wrapped >= period)
        {
            wrapped = 0;
        }

        double normalized = origin + wrapped;
        if (normalized == value)
        {
            return false;
        }

        value = normalized;
        return true;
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
        RectD previous = body.PrevRect;

        foreach (Obstacle obstacle in _cache.Obstacles)
        {
            if (obstacle.Hwnd == body.Hwnd || obstacle.Movable)
            {
                // Ordinary windows are simulated as bodies; the body/body pass below uses their
                // live rectangles and velocities instead of the cached snapshot.
                continue;
            }

            if (!body.Rect.Intersects(obstacle.Rect))
            {
                continue;
            }

            if (previous.Intersects(obstacle.PrevRect))
            {
                // Already overlapping before this move: no collision until they have separated.
                continue;
            }

            ResolveCollision(body, obstacle.Rect, null, Vec2.Zero, settings);
        }

        for (int i = 0; i < _bodies.Count; i++)
        {
            Body other = _bodies[i];
            if (ReferenceEquals(other, body))
            {
                continue;
            }

            if (!body.Rect.Intersects(other.Rect))
            {
                continue;
            }

            if (previous.Intersects(other.PrevRect))
            {
                // Already overlapping before this move: pass through until separated.
                continue;
            }

            if (settings.Mode == CollisionMode.TwoBody)
            {
                ResolveCollision(body, other.Rect, other, Vec2.Zero, settings);
            }
            else
            {
                // Solid obstacle model: the other window behaves like an infinite mass that moves
                // with its own velocity, so its motion still pushes the body away.
                ResolveCollision(body, other.Rect, null, other.Velocity, settings);
            }
        }
    }

    /// <summary>
    /// Resolves one overlap along the axis of least penetration. <paramref name="other"/> is null
    /// when the obstacle is treated as an immovable wall moving at <paramref name="obstacleVelocity"/>.
    /// </summary>
    private static void ResolveCollision(
        Body body,
        RectD obstacle,
        Body? other,
        Vec2 obstacleVelocity,
        BouncerSettings settings)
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

        // The windows touched: gravity can let a slow body rest on this support.
        body.InContact = true;
        if (other is not null)
        {
            other.InContact = true;
        }

        // Positional correction along the impact normal. Only the moving body is separated; the
        // hit window receives its share through the velocity exchange. Splitting the correction
        // between both windows leaves sub-pixel residual overlaps once a stack rests on a wall,
        // and the previous-frame rule would then stop resolving the contact.
        double separation = penetration + PenetrationSlop;
        body.Rect = body.Rect.Offset(normal.X * separation, normal.Y * separation);

        double vn1 = body.Velocity.Dot(normal);
        Vec2 tangent1 = body.Velocity - normal * vn1;

        double e = Math.Clamp(settings.Restitution, 0, 1);
        double friction = Math.Clamp(settings.CollisionFriction, 0, 1);

        double newVn1;
        if (other is null)
        {
            double vn2 = obstacleVelocity.Dot(normal);
            if (vn1 - vn2 >= 0)
            {
                // Already separating: only the overlap needed fixing.
                return;
            }

            // Infinite mass: reflect the relative normal velocity with restitution.
            newVn1 = vn2 - e * (vn1 - vn2);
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

            other.Velocity = (tangent2 + normal * newVn2).ClampedTo(settings.MaxSpeed);
        }

        body.Velocity = (tangent1 + normal * newVn1).ClampedTo(settings.MaxSpeed);
    }

    private Body? FindBody(IntPtr hwnd)
    {
        foreach (Body body in _bodies)
        {
            if (body.Hwnd == hwnd)
            {
                return body;
            }
        }

        return null;
    }

    private static double MassOf(RectD rect) => Math.Max(1.0, rect.Area);
}
