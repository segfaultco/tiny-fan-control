# Product

<!-- impeccable:product-schema 1 -->

## Platform

windows (native WinUI 3 desktop app; none of web, ios, android or adaptive applies)

## Users

PC enthusiasts (confirmed 2026-12-06): people who built or tune their own machine, know what a fan header is, and want precise control over noise and cooling. Copy can be terse and technical. Laptop and gaming-handheld owners are also supported, but the voice is written for the enthusiast.

## Product Purpose

TinyFanControl drives a Windows PC's fans from its temperature sensors. A background service owns the hardware (through LibreHardwareMonitor) and runs named fan curves; the WinUI app and a CLI talk to it over a named pipe. Success: fans follow curves the user set, quietly, without the user thinking about it again.

## Positioning

Curve-first: a curve reads one sensor and drives a set of fans, and fans that no curve drives are listed apart. The service keeps working with the app closed; the app lives in the tray.

## Operating Context

- Tray-resident app: the main window opens on demand, the tray flyout shows status at a glance.
- Used at the desk, often while the machine is under load or while the user listens to which fan is loud.
- Hardware names come from the sensors ("Nuvoton NCT6798D - Fan #3") and rarely say where a fan physically is.

## Capabilities and Constraints

- Curves: create, edit points, presets, hysteresis, probe interval; apply to the service.
- Fans can be controllable or monitor-only. Graphics-card fans report as GPU hardware.
- The first-boot machine setup (device kind and fan positions) is stored by the WinUI app in its local settings, not in the service; the CLI does not know the layout (decided 2026-12-06).
- The service can run one fan at full speed so the user can find it; it hands the fan back when told to, or after 60 seconds. Some firmware (Dell) speeds up all of its fans at once, and monitor-only fans can't be sped up, so live RPM still matters.
- When the service reports no controllable fan, setup offers an optional "Find fan controls" step. The search reads only the firmware's tables. Testing a control the firmware points to first watches the embedded controller under CPU load for about a minute, writing nothing, and writes only once that found the fan. Users explicitly test a proposed control before accepting it; the confirmation dialog defaults to Cancel. A passed, accepted test saves a profile private to this device, which drives the fan at once. Any signed-in user may test and accept, including through `tinyfancontrol discover` (decided 2026-12-12).
- Tests pause curves for up to twelve minutes and attempt to restore firmware control on every exit. The service reports an unconfirmed return and retries recovery on startup after an interrupted test.
- Unpackaged, self-contained WinUI 3 app (Windows App SDK 2.7, .NET 11), Debug snapshot harness via `TINYFANCONTROL_SNAPSHOT` + `--demo`.

## Brand Commitments

- The isometric graphite fan icon (`assets/icon/*.svg`): a black variant on light surfaces, a white variant on dark ones. In-app illustrations of hardware follow its isometric style and material.
- Fluent / Mica shell with the system accent; the curve editor's dot-matrix chart is the app's signature data graphic.
- Motion respects Windows' "Animation effects" setting.

## Evidence on Hand

- Demo hardware in `src/TinyFanControl.WinUI3/Services/DemoDaemonClient.cs` (synthetic: Ryzen 7 7700X, RX 9070 XT, Nuvoton board, eight fans: Fan #6 stops below 50 % and Fan #7 is an empty header, so both read 0 RPM and the setup checks them); with `--demo-laptop`, a ThinkPad-like laptop with no fan it can control, whose search, test and outcomes are made up in `DemoDaemonClient.Discovery.cs`.
- No testimonials, benchmarks or user research exist; do not invent them.

## Product Principles

1. The hardware is the subject: show the user's own machine and fans, live, rather than describing them.
2. Precise over friendly: name the sensor, the fan and the number.
3. Nothing surprising happens to the fans: the app says what an action will do before it does it.
4. The app stays out of the way once set up.

## Accessibility & Inclusion

Every control reachable by keyboard and named for screen readers; motion off when Windows animation effects are off; both light and dark themes.
