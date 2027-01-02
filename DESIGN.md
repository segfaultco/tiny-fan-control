---
name: TinyFanControl
description: Native Windows controls for editing curves and placing live fans on an isometric machine.
colors:
  graphite: "#4B4B53"
  aluminium: "#E9E9EE"
  cooler-light: "#7C3AED"
  cooler-dark: "#9D7BFF"
  warmer-light: "#D6336C"
  warmer-dark: "#FF7096"
typography:
  title: {fontFamily: "XamlAutoFontFamily", fontSize: "28px", fontWeight: 600}
  subtitle: {fontFamily: "XamlAutoFontFamily", fontSize: "20px", fontWeight: 600}
  stat-value: {fontFamily: "XamlAutoFontFamily", fontSize: "18px", fontWeight: 600, lineHeight: "22px"}
  body-strong: {fontFamily: "XamlAutoFontFamily", fontSize: "14px", fontWeight: 600}
  body: {fontFamily: "XamlAutoFontFamily", fontSize: "14px", fontWeight: 400}
  caption: {fontFamily: "XamlAutoFontFamily", fontSize: "12px", fontWeight: 400}
rounded:
  control: "4px"
  overlay: "8px"
spacing:
  step-gap: "4px"
  column-gap: "8px"
  row-gap: "12px"
  group-gap: "16px"
  option-gap: "24px"
components:
  button-accent: {typography: "{typography.body}", rounded: "{rounded.control}", padding: "5px 11px 6px"}
  button-default: {typography: "{typography.body}", rounded: "{rounded.control}", padding: "5px 11px 6px"}
  evidence-link: {typography: "{typography.body}", padding: "5px 0"}
  position-list: {typography: "{typography.body}", width: "148px", rounded: "{rounded.control}"}
  step-bar: {height: "3px", rounded: "1.5px"}
  speed-bar: {height: "4px", rounded: "2px"}
  machine-stage: {rounded: "{rounded.overlay}", padding: "24px 32px"}
---

# Design System: TinyFanControl

## Overview

**Creative North Star** — The user's own machine

The machine is the setup surface. Choosing a form factor redraws the case. Placing a fan on the model changes the position in its row, and picking a position in the row changes the model. The same machine stays visible in miniature in the sidebar.

The curve editor follows the same principle. A change to a point appears on the dot matrix alongside the current reading. The model and chart carry the detail, leaving familiar Windows controls to handle selection, editing and confirmation.

**Key characteristics**

- Graphite hardware on light surfaces and pale aluminium on dark surfaces.
- Live readings paired with names, units and a visible selection.
- One prominent next action and room for technical evidence on demand.

## Colors

The shell follows Windows. The fixed colors above belong to the hardware illustration and chart. Resolve UI colors through `ThemeResource` so they respond to theme and accent changes.

- **System accent** marks the main action, step progress and the edited curve. Use `AccentButtonStyle` and `AccentFillColorDefaultBrush`.
- **Graphite and aluminium** are samples from the top-face gradients in `MachineModel.Palette`. Use the full material palette for the case, fan blades and recesses.
- **Cooler and warmer** mark the two hysteresis edges. `App.xaml` supplies violet and pink theme variants and switches both to the system hotlight color in high contrast. Keep the chart labels visible.
- **Neutral text** uses the primary brush for names and values and `TextFillColorSecondaryBrush` for context. Use the Windows status brushes for warnings and success.

**The Selection Rule.** On the machine, use the accent to distinguish the selected fan and the slots where it can go. Keep the other fans in the material palette.

## Typography

Use the WinUI text styles and let Windows select the UI typeface and language fallback. The sizes in the tokens represent default device-independent pixels (DIPs). Keep system text scaling.

- **Title** names the current step. **Subtitle** names the machine under the model.
- **Body strong** identifies a section or candidate. **Body** explains the choice.
- **Caption** carries step counts, evidence and secondary readings. `StatValueStyle` and `StatLabelStyle` align a value and its caption to the right in detail headers.

## Layout

`MainWindow.xaml` starts at 1040 × 700 DIPs with an 880 × 560 minimum. A 280-DIP sidebar sits beside fluid detail content. Setup replaces that split with a 400-DIP question column and a flexible model stage. Both use an 8-DIP gutter. Window-wide notices, such as an update or a lost service, sit at the foot of the left column, above the machine button or the setup’s buttons, so the detail content never changes size. When the service stays unreachable, a single centered composition on plain Mica replaces the split.

Within setup, keep the heading and navigation outside the scrolling content. Allow 8 DIPs between related controls, 12 between row columns and 24 between candidate groups. The nameplate sits below the model.

## Elevation & Depth

Base Mica backs the window. A layer fill and a fine card stroke separate the model from the questions. Inside the model, shaded faces, recessed blades and soft contact shadows show where parts sit. Leave standard dialogs and flyouts to WinUI.

Use `Services/Motion.cs` for the short rise and fade on entry and for step progress. Move the questions and nameplate together while the overlapping machine parts stay opaque. Fans turn only while the window is the active one. Respect `UISettings.AnimationsEnabled`.

## Shapes

Use `ControlCornerRadius` for controls and `OverlayCornerRadius` for larger panels. Step tracks and measured-speed bars have round ends. On the machine, a dashed outline and plus sign identify an open slot, while the selected fan has a solid outline.

## Components

- **Buttons.** Pair an accent action such as Apply with a default alternative such as Revert. Keep native hover, pressed, disabled and keyboard focus states. The hardware test dialog defaults to Cancel and names the write action “Run the test”.
- **Setup navigation.** Show one track per available step and a text count. Keep Back and the way forward together. A skippable step has its own action in the content area.
- **Evidence.** Place the action beside the candidate name. Show the explanation below it. A text link reveals selectable findings and changes to “Hide evidence” while open.
- **Fan placement.** Pair the live RPM and fan name with a position combo box. The spin-up toggle is available for controllable fans. A monitor-only row keeps its reading and position selector. The list shows only fans known to be there: a controllable fan that reads 0 RPM joins once the check that runs on arrival saw it spin, and an empty header never shows. The spin-up toggles never wait for that check.
- **Measurements.** Align level labels, proportional bars and right-aligned speeds in columns. Scale to the fastest measured speed. A failed return to firmware control gets a visible error and recovery guidance.
- **Curve editor.** Keep compact numeric inputs alongside the dot-matrix chart so a point can be edited precisely. Apply and Revert act on the draft.
- **Settings.** A dialog, not a page, grouped as Windows Settings is, with a heading over each stack of `SettingsCard`s. A setting takes effect at once, without Apply. One that has nothing behind it yet is off, disabled and marked “Coming later”. Leave out status, links and duplicates of the sidebar. Feedback is a bare icon beside the Settings row.
- **Tray flyout.** Read-only, and only the curves. Each curve's sensor and fans get a lane with the last 30 s in the curve editor's dot matrix, on one time grid, so a rising temperature lines up with the fans it speeds up. A missing reading is an unlit column. Fan lanes start with gaps, because with no client watching the service keeps only the speeds it reads anyway.
- **Service unavailable.** Takes the whole window, on plain Mica without a card. It can come before the setup, so it never draws the machine. The app’s icon stands beside one left-aligned column, with its housing open and its blades only a dashed outline: the body is the app, and the service that makes it turn is missing. The column has a short headline, one or two sentences, and the action that most likely helps, with a shield when Windows will ask for an administrator. Below come at most two further steps, and links. The error itself stays behind “Show details”, unless nothing else says what is wrong.

## Do's and Don'ts

### Do

- **Do** keep fan positions available through both the model and the position list.
- **Do** preserve keyboard focus, accessible names and text equivalents for live status.
- **Do** check the light and dark themes with Windows animation effects turned off.

### Don't

- **Don't** copy the accent from a screenshot into a brush.
- **Don't** display a missing speed as 0 RPM. A stopped fan and a missing reading mean different things.
- **Don't** stack a second card around an item that already has a heading, action and disclosure.
