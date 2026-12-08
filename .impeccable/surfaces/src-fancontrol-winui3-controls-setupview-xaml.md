---
version: 1
slug: "src-fancontrol-winui3-controls-setupview-xaml"
primary_target: "src/FanControl.WinUI3/Controls/SetupView.xaml"
related_targets: ["src/FanControl.WinUI3/Controls/MachineModel.cs"]
---

# Machine setup (first boot)

Scope: the first-run setup that opens in the main window when no machine profile is saved, and again from the sidebar's machine button. Mode: Operate. Two steps: machine kind, then fan positions.

Audience and job: a PC enthusiast telling the app what they own and where each reported fan physically sits, so later screens can say "Front, top" instead of "Fan #3".

Constraints: native WinUI 3 controls only; inherits the app's Fluent/Mica shell and system accent; stored in the app's local settings; a fan is identified by spinning it up on request (60 seconds at most, never slower than normal), with live RPM where the hardware can't single one out.

## Direction contract

THESIS: The user's own machine, drawn in the app icon's isometric graphite, is the setup. The category default (a form of dropdowns beside a stock illustration) is refused: every choice redraws the machine.

OWN-WORLD: Mica shell, Fluent controls, system accent. The model uses the icon's material: graphite gradients on light theme, pale aluminium on dark theme, the icon's own blade shape, the accent only for the selected fan and open slots.

STORY: Pick tower, small form factor, laptop or handheld and watch the model become it. Then match each reported fan to a place; it appears on the model, spinning at its live speed. Finish, and the sidebar keeps the little model.

FIRST VIEWPORT: Left column 380 px: two step bars, step caption, title, help, the choice list, footer with Skip, Back and Next. Right, the rest: a layer card holding the isometric model at about 70% of its height, a name plate under it.

FORM: seed: none (pinned) — "we provide a little isometric model (similar to our fan icon)… in the second step… which fan is at the front and which fan is at the bottom or the top side or the rear side. And that… update… the full isometric representation of their machine." Signature interaction: clicking an open slot on the model places the selected fan there.

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance
