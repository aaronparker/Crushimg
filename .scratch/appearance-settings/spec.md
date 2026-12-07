# Appearance settings and categories

Status: ready-for-agent

## Agreed behaviour

Add an App theme expander under an Appearance category in Settings. Use the
provided screenshot as guidance for the expander, descriptive text, and radio
buttons, not as a pixel-exact layout requirement.

The choices are Light, Dark, and Use system setting. Use system setting is the
default for users without a saved preference. Persist the preference per user
in both packaged and unpackaged builds, using the existing settings stores.

Apply changes immediately throughout the app without restarting. When Use
system setting is selected, follow subsequent Windows theme changes. Windows
high contrast remains authoritative. Preserve existing accessibility and
theme-sensitive caption and backdrop behaviour.

Organize Settings in this order:

1. Appearance: App theme.
2. Image processing: the existing Optimization, Metadata, and Output expanders.
3. Performance: Process priority, specified separately.
4. About: separate from the three settings categories.

Preserve every existing setting, saved value, default, and behaviour. Follow
the existing localization and settings-control patterns.

## Acceptance criteria

- First launch without a theme preference follows the Windows theme.
- Light and Dark apply immediately across the app and survive relaunch.
- Use system setting responds to Windows theme changes while the app is open.
- High contrast remains usable regardless of the saved theme preference.
- Existing settings retain their values and functionality after regrouping.
- Theme persistence works with both existing packaged and unpackaged stores.

## Context

Settings currently reside in `src\ImageOptimizer\MainPage.xaml`. Theme-sensitive
caption and backdrop handling resides in
`src\ImageOptimizer\MainWindow.xaml.cs`.

See [Process priority settings](..\process-priority-settings\spec.md) for the
Performance category.

This specification records the confirmed design interview; it does not
represent an implemented feature.
