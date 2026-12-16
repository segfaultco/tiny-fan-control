---
version: 1
slug: "src-tinyfancontrol-winui3-controls-settingsdialog-xaml"
primary_target: "src/TinyFanControl.WinUI3/Controls/SettingsDialog.xaml"
related_targets: ["src/TinyFanControl.WinUI3/Controls/FeedbackButton.xaml"]
---

# Settings and feedback

Scope: the Settings dialog, opened from the last sidebar row or Ctrl+comma, and the feedback button beside that row. Mode: Operate.

Audience and job: a PC enthusiast who comes once to change the theme or the temperature unit, or to find the version and the repository, and, once there is an updater, to check for one. Feedback is rarer still, so it's a bare icon.

Constraints (decided 2026-12-07): Hardware and the machine button stay in the sidebar; feedback is a prefilled GitHub issue that the user submits in the browser. Each setting takes effect at once and has no Apply.

Constraints (decided 2026-12-08, by the user): settings are a modal, not a page, grouped as in Windows Settings with the Community Toolkit's SettingsCard; feedback is out of the title bar, a subtle bug icon without a label at the right end of the Settings row.

Constraints (decided 2026-12-12, by the user): three more settings, start at sign-in, keep running in the tray when closed, and check for updates automatically. While the repository is private they are visible but off and disabled, so people see they're coming. Each says so and says what happens until then: the installer starts the app in the tray at every sign-in, closing the window keeps it in the tray, and no build has an updater. The first two have nothing behind them; the third follows the updater and goes live with it.

Constraints (decided 2026-12-14, by the user): start at sign-in is dropped, as the service always runs and opens the app in the tray at every sign-in. Close to tray is live, on by default; off, closing the window exits the app while the service keeps the curves.

## Direction contract

THESIS: Settings nobody has to learn, only as long as the settings that exist, and the three the user wants seen before they work. A dialog padded with status, duplicates of the sidebar and links is refused; the updater's status shows only while there is an updater.

OWN-WORLD: Inherits the Fluent/Mica shell and speaks Windows Settings: a heading over each stack of SettingsCards, on the window's own fill. System accent only in the controls.

STORY: Find the setting, change it, see the window behind answer. Close.

FIRST VIEWPORT: Appearance, Closing, Updates and About appear in that order. At the default window size all six rows fit. Close stays in the upper right as the cards scroll in shorter windows. Esc also dismisses the dialog.

The dialog is 600 DIPs wide. Each card has a 60 DIP minimum height and can grow for larger text or long errors. A single line describes current behavior, with “Coming later” beside each unavailable switch. When the updater is available, its status and Check now or Install appear above automatic checks. Install closes Settings before asking for confirmation.

FORM: seed: none (pinned) — "Use the same grouping as the one in the windows settings app" Signature interaction: switching °C and °F changes every reading behind the dialog at once, and no curve.

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance
