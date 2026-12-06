# WindowBouncer

Give Windows windows **inertia**: drag a window, let go while still moving, and it keeps
gliding across the desktop — slowing down through an adjustable "air" drag, bouncing off
screen edges and off other windows with an adjustable coefficient of restitution `e`.

A tiny tray application: **Native AOT, no .NET runtime needed, plain Win32 UI, no installer**.

## Features

- **Release-and-glide inertia.** The release velocity is measured from the window's own motion,
  so it works for any window — including apps with custom drag behaviour or custom title bars.
- **Air drag coefficient `k`.** Velocity decays as `v(t) = v0 * exp(-k * t)`, integrated exactly
  each step, so the deceleration does not depend on the tick rate.
- **Window-to-window collisions.** Impact is resolved along the axis of least penetration and the
  normal velocity component is solved as a 1D impact with restitution `e`.
- **Two collision models.**
  - *Movable obstacle* (default) — the hit window is pushed too; mass is proportional to window area.
  - *Solid obstacle* — the hit window behaves like an infinite mass and never moves.
    With `e = 1` the impact conserves both momentum and mechanical energy, with `e < 1`
    the missing energy is absorbed. Only ordinary resizable application windows take part:
    maximised windows, topmost windows, dialogs and shell chrome always stay solid.
- **Monitor walls.** Each monitor's own edges reflect the window with the same `e`, so a window
  never slides into the dead area of an uneven multi-monitor layout and disappears.
- **Live settings** through the tray menu, persisted to `%APPDATA%\WindowBouncer\settings.json` — or to
  `settings.json` next to the executable when that file exists (see *Portable mode*).
- **No hooks, no injected DLLs.** The drag is detected by observing the cursor and window
  rectangles, and windows are moved with `SetWindowPos`. Nothing is patched inside other processes.

## Physics model

Position is integrated as `x += v * dt`, velocity as `v *= exp(-k * dt)` (air drag).
Fast frames are split into sub-steps so a window cannot tunnel through a thin one.

For a collision, with `n` the outward normal at the contact:

```
v1n' = ((m1 - e*m2) * v1n + (1 + e) * m2 * v2n) / (m1 + m2)
v2n' = ((m2 - e*m1) * v2n + (1 + e) * m1 * v1n) / (m1 + m2)
```

- `e = 1` → perfectly elastic; the normal component of the kinetic energy is conserved.
- `e = 0` → perfectly inelastic; the two normal velocities equalise (no bounce).
- `m2 = ∞` (immovable model) → `v1n' = -e * v1n`.
- The tangential component is untouched unless *tangential friction* is raised above 0.

Window mass is its screen area in px², so a large window barely slows down when it hits a
small one — which is what "more mass" intuitively implies. The overlap is corrected along the
impact normal so the windows never stay stuck inside each other.

Windows the dragged window already overlapped when the flight started (a large window behind it, for
example) are not obstacles until it has left them completely: a window cannot hit something it has
been sitting on top of all along. That rule is what keeps a launch from turning into a wild bounce.

## Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| Effect enabled | on | Global switch for the whole effect. |
| Air drag `k` (1/s) | 2.5 | Exponential decay rate. 2.5 ≈ 92 % of the speed lost per second; the glide length is roughly `v0 / k`. |
| Restitution `e` | 0.85 | Bounce strength for window/window and window/screen impacts (0 = no bounce). |
| Tangential friction | 0.0 | 0 = frictionless slide along the contact, 1 = tangential velocity fully lost. |
| Launch speed threshold (px/s) | 140 | Release slower than this and the window just stops where it is. |
| Rest speed (px/s) | 25 | Below this speed the window is considered at rest. |
| Speed cap (px/s) | 8000 | Upper bound for the release velocity. |
| Max flight time (s) | 15 | Positioning stops after this long even if the window still moves. |
| Collision model | Movable obstacle | `Movable obstacle` (two-body impact, the hit window is pushed too) or `Solid obstacle` (nothing else moves). |

## Usage

1. Build (see below) and start `WindowBouncer.exe`; it lives in the notification area.
2. Double-click the tray icon (or use its context menu) to open the physics settings.
3. Drag any window by its title bar and let go while the pointer is still moving.
4. Adjust `k` and `e`, press **Apply**, and repeat.

Start with `--settings` to open the dialog immediately:

```
WindowBouncer.exe --settings
```

## Portable mode

The tool is a single executable, so it can be carried on a stick or in a folder with its
configuration. Drop a `settings.json` next to `WindowBouncer.exe` and that file wins over the user
profile: it is read at startup and written by **Apply**.

- A file next to the exe exists → portable mode, `%APPDATA%` is never touched.
- No such file → `%APPDATA%\WindowBouncer\settings.json`, shared by every copy of the exe.
- The choice is made once per process, so a running instance never switches files underneath you.
- The title bar shows `(portable)`, and the dialog prints the path it uses.
- An empty `settings.json` is enough to switch a folder into portable mode: it loads the defaults and
  is rewritten in the current format on the first **Apply**.

Notes and limitations:

- Maximised, minimised, DWM-cloaked windows, `WS_EX_TOOLWINDOW` palettes and shell chrome
  (taskbar, desktop, notification overflow) are ignored entirely.
- A window can never be parked outside the desktop: the desktop box clamp is applied after every
  collision, and a hung or pinned window is never moved at all.
- Only the position of a window is animated; size, z-order and focus are never changed.
- Windows are repositioned with `SWP_ASYNCWINDOWPOS`, so a hung target application cannot block
  the simulation thread.
- Something must be *observed* to be a drag: the window rectangle has to follow the cursor.
  Dragging inside a document (text selection) therefore never launches a flight.
- Grabbing a flying window again cancels its flight immediately.
- The settings dialog uses stock Win32 controls: no WinForms/WPF, which is what keeps Native AOT
  viable and the binary small.

## Build

Requirements: Windows x64 and the .NET 11 SDK.

```powershell
.\build.ps1
```

`build.ps1` renders `Assets\windowbouncer.ico` with System.Drawing (the repository holds no binary
assets) and then runs `dotnet publish`. Calling `dotnet publish -c Release -r win-x64` directly
works as well; the executable simply falls back to the stock application icon if the .ico is missing.

The Native AOT executable is written to `artifacts\WindowBouncer.exe` (a few MB, no runtime
dependency). Pass `-Output <dir>` to `build.ps1` to change that location.

`dotnet build -c Release` only compiles the project without producing the AOT image, which is
handy for fast iteration.

## Layout

```
Core/   physics (Vec2, RectD, Body, Simulation), settings, drag detection, engine loop
Win32/  P/Invoke layer, window enumeration / obstacle cache, screen metrics
UI/     tray icon, Win32 settings dialog, window class plumbing
```

## License

MIT — see [LICENSE](LICENSE).
