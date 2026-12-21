# Product

<!-- impeccable:product-schema 1 -->

## Platform

windows (native WinUI 3 desktop app)

## Users

PC enthusiasts: people who built or tune their own machine, know what a fan header is, and want precise control over noise and cooling. Copy can be terse and technical. Laptop and gaming-handheld owners are also supported, but the voice is written for the enthusiast.

## Product Purpose

TinyFanControl drives a Windows PC's fans from its temperature sensors. Success: fans follow curves the user set, quietly, without the user thinking about it again.

## Positioning

Curve-first: a curve reads one sensor and drives a set of fans, and fans that no curve drives are listed apart. The service keeps working with the app closed; the app lives in the tray.

## Operating Context

- Tray-resident app: the main window opens on demand, the tray flyout shows status at a glance.
- Used at the desk, often while the machine is under load or while the user listens to which fan is loud.
- Hardware names come from the sensors ("Nuvoton NCT6798D - Fan #3") and rarely say where a fan physically is.

## Capabilities and Constraints

- Fans can be controllable or monitor-only. Graphics-card fans report as GPU hardware.
- The machine setup (device kind and fan positions) is the app's own setting: the service and the CLI don't know it.
- The service can run one fan at full speed so the user can find it, for up to 60 seconds. Some firmware (Dell) speeds up all of its fans at once, and monitor-only fans can't be sped up, so live RPM still matters.
- When the service finds no controllable fan, setup offers an optional "Find fan controls" step. The search only reads the firmware's tables. The user must ask for a test before anything is written, and accept its result before a curve can drive the fan. Any signed-in user may do both.
- A test pauses the curves for up to twelve minutes. It tries to hand the fan back on every exit, and says so when it couldn't confirm that.

## Brand Commitments

- The isometric graphite fan icon (`assets/icon/*.svg`): a black variant on light surfaces, a white variant on dark ones. In-app illustrations of hardware follow its isometric style and material.
- Fluent / Mica shell with the system accent; the curve editor's dot-matrix chart is the app's signature data graphic.
- Motion respects Windows' "Animation effects" setting.

## Evidence on Hand

Only the demo's made-up hardware. No testimonials, benchmarks or user research exist; do not invent them.

## Product Principles

1. The hardware is the subject: show the user's own machine and fans, live, rather than describing them.
2. Precise over friendly: name the sensor, the fan and the number.
3. Nothing surprising happens to the fans: the app says what an action will do before it does it.
4. The app stays out of the way once set up.

## Accessibility & Inclusion

Every control reachable by keyboard and named for screen readers; motion off when Windows animation effects are off; both light and dark themes.
