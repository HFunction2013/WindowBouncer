using System.Runtime.InteropServices;
using WindowBouncer.Core;

namespace WindowBouncer.Win32;

/// <summary>
/// Screen geometry in physical pixels. Windows must bounce off the edges of the monitor they are
/// on, not off the bounding box of the whole desktop: with monitors of different heights that box
/// contains areas no pixel is ever drawn on, and a window sent there simply disappears.
/// </summary>
internal static class ScreenMetrics
{
    private static readonly List<RectD> MonitorList = new(8);
    private static readonly NativeMethods.MonitorEnumProc MonitorCallback = OnMonitor;
    private static long _lastMonitorRefresh = long.MinValue;

    /// <summary>Virtual desktop rectangle (spans every monitor).</summary>
    public static RectD VirtualScreen()
    {
        int x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        return RectD.FromLtrb(x, y, x + Math.Max(1, w), y + Math.Max(1, h));
    }

    /// <summary>Cached list of monitor rectangles (refreshed every two seconds).</summary>
    public static IReadOnlyList<RectD> Monitors()
    {
        long now = Environment.TickCount64;
        if (now - _lastMonitorRefresh > 2000 || MonitorList.Count == 0)
        {
            _lastMonitorRefresh = now;
            MonitorList.Clear();
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, MonitorCallback, IntPtr.Zero);
            if (MonitorList.Count == 0)
            {
                MonitorList.Add(VirtualScreen());
            }
        }

        return MonitorList;
    }

    /// <summary>
    /// The monitor whose area a window belongs to: the one containing its centre, otherwise the one
    /// it overlaps most, otherwise the virtual desktop.
    /// </summary>
    public static RectD MonitorFor(RectD rect, RectD fallback)
    {
        IReadOnlyList<RectD> monitors = Monitors();
        double centreX = (rect.Left + rect.Right) * 0.5;
        double centreY = (rect.Top + rect.Bottom) * 0.5;

        foreach (RectD monitor in monitors)
        {
            if (centreX >= monitor.Left && centreX < monitor.Right &&
                centreY >= monitor.Top && centreY < monitor.Bottom)
            {
                return monitor;
            }
        }

        RectD best = fallback;
        double bestOverlap = 0;
        foreach (RectD monitor in monitors)
        {
            double overlapWidth = Math.Min(rect.Right, monitor.Right) - Math.Max(rect.Left, monitor.Left);
            double overlapHeight = Math.Min(rect.Bottom, monitor.Bottom) - Math.Max(rect.Top, monitor.Top);
            if (overlapWidth <= 0 || overlapHeight <= 0)
            {
                continue;
            }

            double overlap = overlapWidth * overlapHeight;
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                best = monitor;
            }
        }

        return best;
    }

    /// <summary>True when another monitor sits directly next to the given monitor on that side.</summary>
    public static bool HasNeighbour(RectD monitor, int dx, int dy, RectD body)
    {
        foreach (RectD other in Monitors())
        {
            bool adjacent = dx switch
            {
                -1 => Math.Abs(other.Right - monitor.Left) <= 4,
                1 => Math.Abs(other.Left - monitor.Right) <= 4,
                _ => false,
            };

            bool verticallyAdjacent = dy switch
            {
                -1 => Math.Abs(other.Bottom - monitor.Top) <= 4,
                1 => Math.Abs(other.Top - monitor.Bottom) <= 4,
                _ => false,
            };

            if (dx != 0 && !adjacent)
            {
                continue;
            }

            if (dy != 0 && !verticallyAdjacent)
            {
                continue;
            }

            // The neighbour has to share a stretch of the edge where the body is crossing.
            if (dx != 0 && Math.Min(body.Bottom, other.Bottom) - Math.Max(body.Top, other.Top) > 0)
            {
                return true;
            }

            if (dy != 0 && Math.Min(body.Right, other.Right) - Math.Max(body.Left, other.Left) > 0)
            {
                return true;
            }
        }

        return false;
    }

    private static int OnMonitor(IntPtr hMonitor, IntPtr hdc, IntPtr lprcMonitor, IntPtr data)
    {
        NativeMethods.MONITORINFO info = new() { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (NativeMethods.GetMonitorInfo(hMonitor, ref info))
        {
            RectD rect = RectD.FromLtrb(
                info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom);
            if (rect.Width > 0 && rect.Height > 0)
            {
                MonitorList.Add(rect);
            }
        }

        return 1;
    }
}

/// <summary>
/// A top-level window snapshot. <see cref="Movable"/> says whether it is a plain application
/// window that is simulated as a physics body (and can be pushed); shell chrome, tool palettes,
/// minimised and maximised windows stay immovable static obstacles.
/// <see cref="PrevRect"/> is the rectangle from the previous refresh: a collision is only resolved
/// when the two rectangles were disjoint before the move.
/// </summary>
internal readonly record struct Obstacle(IntPtr Hwnd, RectD Rect, RectD PrevRect, bool Movable);

/// <summary>
/// Cached snapshots of every other top-level window. Enumerating windows is expensive, so the
/// snapshot is refreshed a few times per second instead of on every physics tick.
/// </summary>
internal sealed class WindowCache
{
    /// <summary>Default refresh interval used while nothing is flying.</summary>
    public const double IdleRefreshSeconds = 0.15;

    /// <summary>Faster refresh while a window is flying: stale rectangles cause phantom hits.</summary>
    public const double ActiveRefreshSeconds = 0.03;

    // Shell chrome that must never be treated as an obstacle at all: it sits on top of the
    // desktop, it cannot be moved and hitting it would bounce windows around the taskbar.
    private static readonly string[] IgnoredClasses =
    {
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Progman",
        "WorkerW",
        "NotifyIconOverflowWindow",
        "TaskListThumbnailWnd",
        "MultitaskingViewFrame",
        "ForegroundStaging",
        "Windows.UI.Core.CoreWindow",
        "ApplicationManager_DesktopShellWindow",
        "EdgeUiInputTopWndClass",
        "EdgeUiInputWndClass",
        "XamlExplorerHostIslandWindow",
        "DesktopWindowXamlSource",
    };

    private readonly List<Obstacle> _obstacles = new(64);
    private readonly List<Obstacle> _build = new(64);
    private readonly List<Obstacle> _next = new(64);
    private readonly NativeMethods.EnumWindowsProc _callback;
    private IReadOnlyCollection<IntPtr> _excluded = Array.Empty<IntPtr>();
    private double _lastRefresh = double.NegativeInfinity;
    private double _interval = IdleRefreshSeconds;

    public WindowCache()
    {
        _callback = OnWindow;
    }

    public IReadOnlyList<Obstacle> Obstacles => _obstacles;

    public RectD Bounds { get; private set; } = RectD.FromLtrb(0, 0, 1920, 1080);

    public void Refresh(double now, IReadOnlyCollection<IntPtr> excluded, bool force = false, double? intervalSeconds = null)
    {
        double interval = intervalSeconds ?? _interval;
        if (!force && now - _lastRefresh < interval)
        {
            return;
        }

        _lastRefresh = now;
        _interval = interval;
        _excluded = excluded;
        RectD bounds = ScreenMetrics.VirtualScreen();
        Bounds = bounds;

        _build.Clear();
        NativeMethods.EnumWindows(_callback, IntPtr.Zero);

        // Carry the previous rectangle of every window over so pair checks can tell an already
        // overlapping pair from a fresh contact.
        _next.Clear();
        foreach (Obstacle fresh in _build)
        {
            RectD previous = fresh.Rect;
            foreach (Obstacle old in _obstacles)
            {
                if (old.Hwnd == fresh.Hwnd)
                {
                    previous = old.Rect;
                    break;
                }
            }

            _next.Add(fresh with { PrevRect = previous });
        }

        _obstacles.Clear();
        _obstacles.AddRange(_next);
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

        _build.Add(new Obstacle(hwnd, r, r, IsMovable(hwnd)));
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

        // DWM-cloaked windows (mostly suspended UWP shells) are invisible but keep a valid rect.
        int cloaked;
        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 &&
            cloaked != 0)
        {
            return false;
        }

        if (IsIgnoredClass(hwnd))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Window-like application windows are simulated as bodies: owned dialogs, topmost windows,
    /// fixed-size windows and modern frameless resizable windows all qualify. A window only stays
    /// static when it is maximised (its rectangle is the whole monitor), when it has neither a
    /// caption nor a resize frame (borderless overlays, splash popups) or when it is too small to
    /// be a real window.
    /// </summary>
    internal static bool IsMovable(IntPtr hwnd)
    {
        if (NativeMethods.IsZoomed(hwnd))
        {
            return false;
        }

        long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
        bool caption = (style & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION;
        bool resizable = (style & NativeMethods.WS_THICKFRAME) != 0;
        if (!caption && !resizable)
        {
            return false;
        }

        // Tool windows are usually palettes, tooltips or IME lists; only a tool window that still
        // carries full window chrome is an ordinary application window worth simulating.
        long extendedStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        if ((extendedStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0 && !(caption && resizable))
        {
            return false;
        }

        if (!NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT rect))
        {
            return false;
        }

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        return width >= MinimumWindowWidth && height >= MinimumWindowHeight;
    }

    /// <summary>Windows below this size are palettes, tooltips or stray popups, not app windows.</summary>
    internal const int MinimumWindowWidth = 80;
    internal const int MinimumWindowHeight = 40;

    /// <summary>True when the window class belongs to the desktop shell or another ignored surface.</summary>
    internal static bool IsIgnoredClass(IntPtr hwnd)
    {
        var builder = new System.Text.StringBuilder(256);
        int length = NativeMethods.GetClassName(hwnd, builder, builder.Capacity);
        if (length <= 0)
        {
            return false;
        }

        string name = builder.ToString();
        foreach (string ignored in IgnoredClasses)
        {
            if (name == ignored)
            {
                return true;
            }
        }

        return false;
    }
}
