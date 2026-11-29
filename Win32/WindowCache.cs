using WindowBouncer.Core;

namespace WindowBouncer.Win32;

/// <summary>Virtual desktop rectangle in physical pixels (spans every monitor).</summary>
internal static class ScreenMetrics
{
    public static RectD VirtualScreen()
    {
        int x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        return RectD.FromLtrb(x, y, x + Math.Max(1, w), y + Math.Max(1, h));
    }
}

/// <summary>A static top-level window that the moving window can bounce off.</summary>
internal readonly record struct Obstacle(IntPtr Hwnd, RectD Rect);

/// <summary>
/// Cached snapshots of every other top-level window. Enumerating windows is expensive,
/// so the snapshot is refreshed a few times per second instead of on every physics tick.
/// </summary>
internal sealed class WindowCache
{
    private const double RefreshIntervalSeconds = 0.15;

    private readonly List<Obstacle> _obstacles = new(64);
    private readonly List<Obstacle> _build = new(64);
    private readonly NativeMethods.EnumWindowsProc _callback;
    private IReadOnlyCollection<IntPtr> _excluded = Array.Empty<IntPtr>();
    private double _lastRefresh = double.NegativeInfinity;

    public WindowCache()
    {
        _callback = OnWindow;
    }

    public IReadOnlyList<Obstacle> Obstacles => _obstacles;

    public RectD Bounds { get; private set; } = RectD.FromLtrb(0, 0, 1920, 1080);

    public void Refresh(double now, IReadOnlyCollection<IntPtr> excluded, bool force = false)
    {
        if (!force && now - _lastRefresh < RefreshIntervalSeconds)
        {
            return;
        }

        _lastRefresh = now;
        _excluded = excluded;
        RectD bounds = ScreenMetrics.VirtualScreen();
        Bounds = bounds;

        _build.Clear();
        NativeMethods.EnumWindows(_callback, IntPtr.Zero);

        _obstacles.Clear();
        _obstacles.AddRange(_build);
    }

    private int OnWindow(IntPtr hwnd, IntPtr lParam)
    {
        if (!IsCandidate(hwnd))
        {
            return 1;
        }

        NativeMethods.RECT rect;
        if (!NativeMethods.GetWindowRect(hwnd, out rect))
        {
            return 1;
        }

        RectD r = RectD.FromLtrb(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (r.Width < 2 || r.Height < 2)
        {
            return 1;
        }

        _build.Add(new Obstacle(hwnd, r));
        return 1;
    }

    private bool IsCandidate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
        {
            return false;
        }

        foreach (IntPtr excluded in _excluded)
        {
            if (excluded == hwnd)
            {
                return false;
            }
        }

        uint processId;
        NativeMethods.GetWindowThreadProcessId(hwnd, out processId);
        if (processId == (uint)Environment.ProcessId)
        {
            return false;
        }

        if ((NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOOLWINDOW) != 0)
        {
            return false;
        }

        // DWM-cloaked windows (mostly suspended UWP shells) are invisible but keep a valid rect.
        int cloaked;
        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 &&
            cloaked != 0)
        {
            return false;
        }

        NativeMethods.RECT rect;
        if (!NativeMethods.GetWindowRect(hwnd, out rect))
        {
            return false;
        }

        double area = (double)Math.Max(0, rect.Right - rect.Left) * Math.Max(0, rect.Bottom - rect.Top);
        // The desktop / WorkerW shells cover the whole virtual screen; they are never interesting.
        if (area >= Bounds.Area * 0.9)
        {
            return false;
        }

        return true;
    }
}
