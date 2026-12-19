using System.Diagnostics;
using WindowBouncer.Win32;

namespace WindowBouncer.Core;

/// <summary>
/// Owns the background loop: observe mouse/window state, integrate physics, move windows.
/// The loop runs on its own thread so the UI thread stays responsive and the simulation keeps
/// a steady cadence regardless of what the UI is doing.
/// </summary>
public sealed class BouncerEngine : IDisposable
{
    private const int TickMilliseconds = 2;

    private readonly Simulation _simulation = new();
    private readonly DragMonitor _dragMonitor = new();
    private readonly Thread _thread;
    private volatile BouncerSettings _settings;
    private volatile bool _running = true;

    public BouncerEngine(BouncerSettings settings)
    {
        _settings = settings.Sanitized();
        _thread = new Thread(RunLoop)
        {
            IsBackground = true,
            Name = "WindowBouncer.Physics",
            Priority = ThreadPriority.AboveNormal,
        };
    }

    public BouncerSettings Settings => _settings;

    public int ActiveBodies => _simulation.ActiveCount;

    public int TrackedWindows => _simulation.BodyCount;

    public void Start()
    {
        _thread.Start();
    }

    public void UpdateSettings(BouncerSettings settings)
    {
        _settings = settings.Sanitized();
    }

    private void RunLoop()
    {
        NativeMethods.TimeBeginPeriod(1);
        var clock = Stopwatch.StartNew();
        double last = clock.Elapsed.TotalSeconds;

        try
        {
            while (_running)
            {
                double now = clock.Elapsed.TotalSeconds;
                double dt = Math.Clamp(now - last, 0.001, 0.05);
                last = now;

                BouncerSettings settings = _settings;

                _dragMonitor.Poll(now);

                IntPtr dragStart = _dragMonitor.TakeDragStart();
                if (dragStart != IntPtr.Zero)
                {
                    _simulation.BeginDrag(dragStart);
                }

                IntPtr dragEnd = _dragMonitor.TakeRelease();
                if (dragEnd != IntPtr.Zero)
                {
                    _simulation.EndDrag(dragEnd);
                }

                LaunchCandidate? launch = _dragMonitor.TakeLaunch();
                if (settings.Enabled && launch is { } candidate &&
                    candidate.Velocity.Length >= settings.LaunchSpeedThreshold)
                {
                    _simulation.Launch(candidate, settings, now);
                }

                _simulation.Step(dt, settings, now);
                _simulation.Apply(settings);

                Thread.Sleep(TickMilliseconds);
            }
        }
        finally
        {
            NativeMethods.TimeEndPeriod(1);
        }
    }

    public void Dispose()
    {
        _running = false;
        if (_thread.IsAlive)
        {
            _thread.Join(500);
        }
    }
}
