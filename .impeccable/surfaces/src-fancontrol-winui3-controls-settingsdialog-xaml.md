---
version: 1
slug: "src-fancontrol-winui3-controls-settingsdialog-xaml"
primary_target: "src/FanControl.WinUI3/Controls/SettingsDialog.xaml"
related_targets: ["src/FanControl.WinUI3/Controls/FeedbackButton.xaml"]
---

# Settings and feedback

Scope: the Settings dialog, opened from the last sidebar row or Ctrl+comma, and the feedback button beside that row. Mode: Operate.

Audience and job: a PC enthusiast who comes once to change the theme or the temperature unit, or to find the version and the repository. Feedback is rarer still, so it's a bare icon.

Constraints (decided 2026-12-07): Hardware and the machine button stay in the sidebar; the app settings are theme and temperature unit only; feedback is a prefilled GitHub issue that the user submits in the browser. Each setting takes effect at once and has no Apply.

Constraints (decided 2026-12-08, by the user): settings are a modal, not a page, grouped as in Windows Settings with the Community Toolkit's SettingsCard; feedback is out of the title bar, a subtle bug icon without a label at the right end of the Settings row.

## Direction contract

THESIS: Settings nobody has to learn, only as long as the settings that exist. A dialog padded with status, duplicates of the sidebar and links is refused.

OWN-WORLD: Inherits the Fluent/Mica shell and speaks Windows Settings: a heading over each stack of SettingsCards, on the window's own fill. System accent only in the controls.

STORY: Find the setting, change it, see the window behind answer. Close.

FIRST VIEWPORT: Two groups, Appearance (theme, temperature unit) and About (version with copyable system details, GitHub), all visible without scrolling at the minimum window size.

FORM: seed: none (pinned) — "Use the same grouping as the one in the windows settings app" Signature interaction: switching °C and °F changes every reading behind the dialog at once, and no curve.

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance
