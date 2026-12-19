using WindowBouncer.Win32;

namespace WindowBouncer.Core;

/// <summary>
/// Detects a window drag purely by observation: while the left button is held, the window under
/// the cursor is sampled; if its rectangle follows the cursor and the button is released while it
/// still moves, a <see cref="LaunchCandidate"/> with the release velocity is produced.
/// No low-level hooks are involved, so nothing can time out or block the input queue.
/// </summary>
public sealed class DragMonitor
{
    /// <summary>Only samples from this recent time span are used to estimate the release velocity.</summary>
    private const double VelocityWindowSeconds = 0.09;

    /// <summary>Below this hard floor the release is always treated as a plain drop.</summary>
    private const double NoiseFloorPxPerSecond = 40.0;

    private struct Sample
    {
        public double T;
        public double X;
        public double Y;
    }

    private readonly List<Sample> _samples = new(128);
    private bool _buttonDown;
    private IntPtr _target;
    private RectD _lastRect;
    private bool _moved;
    private IntPtr _pendingDragStart;
    private IntPtr _pendingRelease;
    private LaunchCandidate? _pendingLaunch;

    /// <summary>Window that started being dragged this tick (the engine cancels its flight).</summary>
    public IntPtr TakeDragStart()
    {
        IntPtr hwnd = _pendingDragStart;
        _pendingDragStart = IntPtr.Zero;
        return hwnd;
    }

    /// <summary>Window whose left button was released this tick (the user is no longer holding it).</summary>
    public IntPtr TakeRelease()
    {
        IntPtr hwnd = _pendingRelease;
        _pendingRelease = IntPtr.Zero;
        return hwnd;
    }

    /// <summary>Release event of this tick, if the window was released while still moving fast.</summary>
    public LaunchCandidate? TakeLaunch()
    {
        LaunchCandidate? launch = _pendingLaunch;
        _pendingLaunch = null;
        return launch;
    }

    public void Poll(double now)
    {
        NativeMethods.POINT cursor;
        NativeMethods.GetCursorPos(out cursor);

        bool buttonDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0;

        if (buttonDown)
        {
            if (!_buttonDown)
            {
                Begin(cursor, now);
            }
            else if (_target != IntPtr.Zero)
            {
                Track(now);
            }

            return;
        }

        if (_buttonDown)
        {
            Release(now);
        }
    }

    private void Begin(NativeMethods.POINT cursor, double now)
    {
        _buttonDown = true;
        _samples.Clear();
        _moved = false;
        _lastRect = default;

        _target = ResolveTarget(cursor);
        if (_target == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.RECT rect;
        if (!NativeMethods.GetWindowRect(_target, out rect))
        {
            _target = IntPtr.Zero;
            return;
        }

        _lastRect = RectD.FromLtrb(rect.Left, rect.Top, rect.Right, rect.Bottom);
        _samples.Add(new Sample { T = now, X = _lastRect.Left, Y = _lastRect.Top });
        _pendingDragStart = _target;
    }

    private void Track(double now)
    {
        NativeMethods.RECT rect;
        if (!NativeMethods.GetWindowRect(_target, out rect))
        {
            // The window disappeared mid-drag.
            _pendingRelease = _target;
            _target = IntPtr.Zero;
            return;
        }

        RectD current = RectD.FromLtrb(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (Math.Abs(current.Left - _lastRect.Left) >= 1 || Math.Abs(current.Top - _lastRect.Top) >= 1)
        {
            _lastRect = current;
            _samples.Add(new Sample { T = now, X = current.Left, Y = current.Top });
            if (_samples.Count > 512)
            {
                _samples.RemoveAt(0);
            }

            _moved = true;
        }
    }

    private void Release(double now)
    {
        _buttonDown = false;
        IntPtr target = _target;
        _target = IntPtr.Zero;

        if (target == IntPtr.Zero)
        {
            _samples.Clear();
            return;
        }

        // Always report the release, even for a plain click without movement: the window goes
        // back into the simulation at rest.
        _pendingRelease = target;

        if (!_moved)
        {
            _samples.Clear();
            return;
        }

        NativeMethods.RECT rect;
        if (!NativeMethods.GetWindowRect(target, out rect))
        {
            _samples.Clear();
            return;
        }

        RectD finalRect = RectD.FromLtrb(rect.Left, rect.Top, rect.Right, rect.Bottom);
        // Anchors the regression at the release instant: holding still before letting go gives ~zero velocity.
        _samples.Add(new Sample { T = now, X = finalRect.Left, Y = finalRect.Top });

        Vec2 velocity = EstimateVelocity(now);
        _samples.Clear();

        if (velocity.Length < NoiseFloorPxPerSecond)
        {
            return;
        }

        _pendingLaunch = new LaunchCandidate(target, finalRect, velocity);
    }

    private Vec2 EstimateVelocity(double now)
    {
        int count = _samples.Count;
        if (count < 2)
        {
            return Vec2.Zero;
        }

        int start = count - 1;
        while (start > 0 && _samples[start - 1].T >= now - VelocityWindowSeconds)
        {
            start--;
        }

        int n = count - start;
        if (n < 2)
        {
            return Vec2.Zero;
        }

        double t0 = _samples[start].T;
        double sumT = 0, sumX = 0, sumY = 0, sumTT = 0, sumTX = 0, sumTY = 0;
        for (int i = start; i < count; i++)
        {
            Sample s = _samples[i];
            double t = s.T - t0;
            sumT += t;
            sumX += s.X;
            sumY += s.Y;
            sumTT += t * t;
            sumTX += t * s.X;
            sumTY += t * s.Y;
        }

        double denominator = n * sumTT - sumT * sumT;
        if (Math.Abs(denominator) < 1e-9)
        {
            return Vec2.Zero;
        }

        double vx = (n * sumTX - sumT * sumX) / denominator;
        double vy = (n * sumTY - sumT * sumY) / denominator;
        return new Vec2(vx, vy);
    }

    /// <summary>Resolves the root window under the cursor if it is a window the user could plausibly drag.</summary>
    private static IntPtr ResolveTarget(NativeMethods.POINT cursor)
    {
        IntPtr hwnd = NativeMethods.WindowFromPoint(cursor);
        if (hwnd == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        IntPtr root = NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);
        if (root == IntPtr.Zero)
        {
            root = hwnd;
        }

        if (!NativeMethods.IsWindowVisible(root) ||
            NativeMethods.IsIconic(root) ||
            NativeMethods.IsZoomed(root))
        {
            return IntPtr.Zero;
        }

        uint processId;
        NativeMethods.GetWindowThreadProcessId(root, out processId);
        if (processId == (uint)Environment.ProcessId)
        {
            return IntPtr.Zero;
        }

        if ((NativeMethods.GetWindowLongPtr(root, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOOLWINDOW) != 0)
        {
            return IntPtr.Zero;
        }

        int cloaked;
        if (NativeMethods.DwmGetWindowAttribute(root, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 &&
            cloaked != 0)
        {
            return IntPtr.Zero;
        }

        NativeMethods.RECT rect;
        if (!NativeMethods.GetWindowRect(root, out rect))
        {
            return IntPtr.Zero;
        }

        double width = rect.Right - rect.Left;
        double height = rect.Bottom - rect.Top;
        if (width < 80 || height < 40)
        {
            // Taskbar, toolbars, stray popups.
            return IntPtr.Zero;
        }

        RectD screen = ScreenMetrics.VirtualScreen();
        if (width * height >= screen.Area * 0.9)
        {
            // Desktop shell.
            return IntPtr.Zero;
        }

        return root;
    }
}
