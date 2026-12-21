---
version: 1
slug: "src-tinyfancontrol-winui3-controls-setupview-xaml"
primary_target: "src/TinyFanControl.WinUI3/Controls/SetupView.xaml"
related_targets: ["src/TinyFanControl.WinUI3/Controls/MachineModel.cs", "src/TinyFanControl.WinUI3/ViewModels/SetupViewModel.cs", "src/TinyFanControl.WinUI3/ViewModels/FanDiscoveryViewModel.cs"]
---

# Machine setup (first boot)

Scope: the first-run setup that opens in the main window when no machine profile is saved, and again from the sidebar's machine button. Mode: Operate. Two steps: machine kind, then fan positions. A machine whose fans the service can't control, but where it can look for their controls (the snapshot has a discovery), gets a skippable third step between them, "Find fan controls", with a consent dialog before its test writes anything.

Audience and job: a PC enthusiast telling the app what they own and where each reported fan physically sits, so later screens can say "Front, top" instead of "Fan #3".

Use native WinUI 3 controls, Fluent, Mica and the system accent. The app saves placement locally. The service saves the accepted fan profile. Fan identification runs at full speed on request for up to 60 seconds. Discovery shows phases, evidence and measured RPM from the service. Only "Run the test" in the confirmation dialog authorizes a test write in the wizard. Cancel is the default. The test has a 60-second limit and reports whether it restored firmware control.

## Direction contract

THESIS: The user's own machine, drawn in the app icon's isometric graphite, is the setup. The category default (a form of dropdowns beside a stock illustration) is refused: every choice redraws the machine.

OWN-WORLD: Mica shell, Fluent controls, system accent. The model uses the icon's material: graphite gradients on light theme, pale aluminium on dark theme, the icon's own blade shape, the accent only for the selected fan and open slots.

STORY: Pick tower, small form factor, laptop or handheld and watch the model become it. On a machine with no fan to control, look for its control: watch the phases, read the evidence, agree to a test, see each level's measured speed, and use it; the found fan appears on the model, spinning at its live speed, and the setup moves on with it picked. Then match each reported fan to a place; it appears on the model, spinning at its live speed. A fan reading 0 RPM joins the list only after it spins in a quiet check run on arrival; empty headers never show. Finish, and the sidebar keeps the little model.

FIRST VIEWPORT: The questions occupy 400 DIPs on the left. This column shows one bar per step, the step count, title, help, choices and navigation. During discovery the progress or result replaces the introduction. The remaining width holds the isometric model with a name plate below.

FORM: seed: none (pinned) — "we provide a little isometric model (similar to our fan icon)… in the second step… which fan is at the front and which fan is at the bottom or the top side or the rear side. And that… update… the full isometric representation of their machine." Signature interaction: clicking an open slot on the model places the selected fan there. On the find step the stage stays empty until a control is accepted: the fan then arrives on the model, in accent, at its live speed; that arrival is the step's one signature moment.

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance
