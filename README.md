# WindowBouncer

Give Windows windows **inertia**: drag a window, let go while still moving, and it keeps
gliding across the desktop — slowing down through an adjustable "air" drag, bouncing off
screen edges and off other windows with an adjustable coefficient of restitution `e`.

A tiny tray application: **Native AOT, no .NET runtime needed, plain Win32 UI, no installer**.

## Features

- **Release-and-glide inertia.** The release velocity is measured from the window's own motion,
  so it works for any window — including apps with custom drag behaviour or custom title bars.
- **Air drag coefficient `k` and gravity `g`.** Velocity decays as `v(t) = v0 * exp(-k * t)`,
  integrated exactly each step, so the deceleration does not depend on the tick rate. Gravity
  (`g`, default `980 px/s²`) pulls along an adjustable direction (default `270°`, i.e. down);
  `g = 0` turns it off.
- **Every window-like application window is simulated.** All visible caption or resizable windows
  are persistent physics bodies — including owned dialogs, topmost windows, fixed-size windows and
  modern frameless resizable windows — not only the one just dragged: with gravity enabled they
  all fall, collide and stack, and a window resting on another falls again as soon as its support
  moves away. While the user holds a window with the left mouse button it is taken out of the
  simulation and rejoins on release (with the release velocity when it is fast enough).
- **Window-to-window collisions.** Impact is resolved along the axis of least penetration and the
  normal velocity component is solved as a 1D impact with restitution `e`. Two windows collide when
  their rectangles did not intersect before the move and do now; windows that already overlapped
  pass through each other until they have separated, then collide normally.
- **Two collision models.**
  - *Movable obstacle* (default) — the hit window is pushed too; mass is proportional to window area.
  - *Solid obstacle* — the hit window behaves like an infinite mass and never moves.
    With `e = 1` the impact conserves both momentum and mechanical energy, with `e < 1`
    the missing energy is absorbed. Only window-like application windows take part: shell chrome,
    tool palettes and maximised windows always stay solid obstacles.
- **Monitor walls.** Each monitor's own edges reflect the window with the same `e`, so a window
  never slides into the dead area of an uneven multi-monitor layout and disappears.
- **ScreenPortal.** Optional mode (off by default) where the virtual desktop behaves like a torus:
  a window that flies off one edge comes back in through the opposite edge with its velocity
  unchanged, instead of bouncing off the edge.
- **`Fun` preset.** One click fills the physics fields with the lossless values (`g = 0`, `k = 0`,
  `e = 1`, friction `0`, launch threshold `10`, rest speed `2`, speed cap and flight time `inf`,
  movable collision model); press **Apply** to use and save them.
- **`inf` input.** Every numeric field accepts `inf` / `infinity` / `∞`; see the settings table.
- **Live settings** through the tray menu, persisted to `%APPDATA%\WindowBouncer\settings.json` — or to
  `settings.json` next to the executable when that file exists (see *Portable mode*).
- **No hooks, no injected DLLs.** The drag is detected by observing the cursor and window
  rectangles, and windows are moved with `SetWindowPos`. Nothing is patched inside other processes.

## Physics model

Motion follows `dv/dt = a - k * v`, where `a` is the gravity acceleration vector and `k` the air
drag. Each sub-step integrates this equation exactly:

```
v(t) = v0 * exp(-k*t) + (a / k) * (1 - exp(-k*t))
s(t) = v0 * (1 - exp(-k*t)) / k + (a / k) * (t - (1 - exp(-k*t)) / k)
```

(`k = 0` falls back to `s = v0*t + a*t²/2`, `v = v0 + a*t`; `k = inf` sets the velocity to zero at
once.) Fast frames are split into sub-steps so a window cannot tunnel through a thin one.

Gravity direction is an angle in degrees: `0° = right`, `90° = up`, `180° = left`, `270° = down`
(counter-clockwise in the usual math convention; screen Y points down, so the Y component is
negated). With gravity enabled, a window whose speed drops below the rest speed only settles when it
is supported by a wall or another window, so a throw that slows down at the top of its arc keeps
falling instead of freezing in mid-air.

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
impact normal by moving the body being stepped; the other window receives its share through the
velocity exchange.

The collision rule is based on the previous rectangle only: a pair only collides when the two
rectangles were disjoint before the move and intersect now. A window that was launched while already
overlapping another window (a large window behind it, for example) therefore passes through it until
they have separated, and collides normally afterwards. The same rule applies to every pair of bodies
and static obstacles, so stacked windows do not explode apart and there is no per-body ignore list.
While the user holds a window with the left mouse button it is excluded from the simulation, so
dragging never fights gravity; on release it rejoins at its actual rectangle.

With **ScreenPortal** enabled the desktop edges no longer reflect: once a window has completely left
the virtual desktop (the bounding box of all monitors) through one edge it is translated to the
opposite edge and keeps its velocity, so it flies out of one side and back in from the other. The
position is wrapped modulo the desktop period, so even a window covering several periods in one
substep lands inside the desktop box; while it straddles the seam it may sit partly outside the
desktop box.

## Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| Effect enabled | on | Global switch for the whole effect. |
| Air drag `k` (1/s) | 2.5 | Exponential decay rate. 2.5 ≈ 92 % of the speed lost per second; the glide length is roughly `v0 / k`. `inf` stops a window immediately. |
| Restitution `e` | 0.85 | Bounce strength for window/window and window/screen impacts (0 = no bounce). `inf` acts as `1`. |
| Tangential friction | 0.0 | 0 = frictionless slide along the contact, 1 = tangential velocity fully lost. `inf` acts as `1`. |
| Gravity `g` (px/s²) | 980 | Constant gravity acceleration; `0` disables gravity. `inf` is clamped to the maximum supported value (`1 000 000`). |
| Gravity direction (deg) | 270 | Pull direction: `0` = right, `90` = up, `180` = left, `270` = down. |
| Launch speed threshold (px/s) | 140 | Release slower than this and the window just stops where it is. `inf` = never launch. |
| Rest speed (px/s) | 25 | Below this speed the window is considered at rest and its velocity is zeroed (with gravity only while supported by a wall or another window; it is re-accelerated whenever gravity can pull it). `inf` stops at once. |
| Speed cap (px/s) | 8000 | Hard upper bound for the velocity, re-applied after every integration step, collision and wall bounce. `inf` = no cap. |
| Max flight time (s) | 15 | The launch impulse expires after this long (velocity is zeroed); gravity, if enabled, can pull the window again from rest. `inf` = never expires. |
| Collision model | Movable obstacle | `Movable obstacle` (two-body impact, the hit window is pushed too) or `Solid obstacle` (nothing else moves). |
| ScreenPortal | off | Wrap around the virtual desktop edges (out one side, in the opposite side) instead of bouncing. |

All numeric fields accept `inf` (also `infinity`, `+inf`, `∞`, any case), and `inf` values are
stored as named floating-point literals in `settings.json`. The **Fun** button fills
the fields with the minimum-energy-loss preset (`g = 0`, `k = 0`, `e = 1`, friction `0`, launch
threshold `10`, rest speed `2`, speed cap `inf`, max flight `inf`, movable collision model); it
only fills the form, **Apply** still saves and activates it.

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

- Minimised, DWM-cloaked windows and shell chrome (taskbar, desktop, notification overflow) are
  ignored entirely. Maximised windows stay static obstacles (and are still collidable on a
  single-monitor desktop); windows with neither a caption nor a resize frame, chrome-less
  `WS_EX_TOOLWINDOW` palettes/tooltips and windows smaller than 80×40 also stay static. Owned
  dialogs, topmost windows, fixed-size windows, frameless resizable windows and fully framed tool
  windows are bodies like any other window.
- A window can never be parked outside the desktop: the desktop box clamp is applied after every
  collision, coordinates are range-checked before they are converted to integers, and a hung or
  pinned window is never moved at all. The only exception is `ScreenPortal`, where the wrapped
  position may straddle the seam while a window leaves one edge and enters the other.
- Only the position of a window is animated; size, z-order and focus are never changed.
- Windows are repositioned with `SWP_ASYNCWINDOWPOS`, so a hung target application cannot block
  the simulation thread.
- Something must be *observed* to be a drag: the window rectangle has to follow the cursor.
  Dragging inside a document (text selection) therefore never launches a flight.
- Pressing the left button on a window pauses the simulation for that window while it is held;
  grabbing a flying window therefore stops it immediately, and it resumes on release.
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
