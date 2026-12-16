---
version: 1
slug: "src-tinyfancontrol-winui3-controls-trayflyoutview-xaml"
primary_target: "src/TinyFanControl.WinUI3/Controls/TrayFlyoutView.xaml"
related_targets: ["src/TinyFanControl.WinUI3/Controls/ReadingTrace.cs"]
---

# Tray flyout

Scope: the tray status flyout (left-click on the tray icon). Mode: Operate. Platform: native WinUI 3, Fluent shell.

Audience and job: an enthusiast at the desk, often under load, glancing at what each curve is doing right now and over the last moments, usually to tell which fan is loud and why. Read-only; editing happens in the main window.

Confirmed (2026-12-14):
- Shows only fan curves. Kept: header with app name, logo and connection indicator (plus the disconnected error bar); footer with Open TinyFanControl and Exit. Dropped: the unassigned-fans line and the update link.
- Each curve lists its sensor and its fans, each with a running chart of the last 30 s in the curve editor's dot-matrix grammar.
- History comes from the service: it keeps the last 30 s of each curve's sensor and fans and sends them in the snapshot. Temperature charts are full when the flyout opens; fan charts fill from then on, because the service doesn't read fan speeds while nobody watches (changed 2026-12-15, it cost about 45 % more CPU per tick on an EC laptop).
- Fan charts plot measured RPM. Each lane (temperature or RPM) is drawn over a band around what its readings did, so steady readings sit part way up and a rise climbs; the value shows the number.

Constraints: a missing reading is an unlit column, never 0 RPM. Both themes, motion off when Windows animation effects are off, every row named for screen readers.

## Direction contract

THESIS: The flyout is a strip-chart rack, not a list of numbers. Every sensor and fan a curve binds gets one lane, and every lane shares one 30 s time grid, so cause (a temperature rising) lines up vertically with effect (fans speeding up). It refuses the category default of a status list with a progress bar per curve.

OWN-WORLD: The incumbent Fluent shell and the curve editor's dot matrix: square cells at an 8 px pitch (the editor uses 10; smaller so seven lanes fit unscrolled), accent body at 55 % with a full-strength cap, unlit cells in the divider stroke, the newest column picked out in the caution color as the chart's "now" column. Text is Segoe UI Variable: body strong for curve names, caption for lane labels, tabular figures for values.

STORY: The user opens the flyout, sees each curve's name with its reading and target, reads down the lanes to see what moved in the last 30 s, and clicks a curve to open it in the main window.

FIRST VIEWPORT: 360 px wide. The header row at the top. Then one block per curve: a name row (name left; "52 °C → 46 %" right), then lanes: a 16 px device icon, a label column (sensor name or fan place, with "Sensor" or the fan name under it), a 15-column by 4-row matrix, and the right-aligned current value in an 80 px column. The footer buttons sit at the bottom. Three curves with five fans fit without scrolling. The matrix lanes are the signature move.

FORM: Aligned lanes, position 6 of the grounded list (dealt lead). seed:9fbf163f941c1d55

FINISH: "unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance"
