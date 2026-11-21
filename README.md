# Dial

A small Windows companion app for the DOIO 4-key + knob macropad (USB `FEED:6060`, QMK + VIA). The pad sends
F13–F20, and Dial turns those keys into actions. It replaces the VIA macros + PowerToys + SoundSwitch chain with one
tray app and one settings page.

![Settings page](docs/settings.png)

## What it does
- **Gestures:** tap, hold and double-tap, plus **chords** (hold one key, press another). Turning the knob while pressing it is just the chord `F16+F18`.
- **Per-app profiles:** bindings follow the app in front, and any key a profile doesn't set falls back to the default profile.
- **Actions:**
  - media keys, master volume and mute, **per-app volume** (the app in front or a named process)
  - mic mute
  - **cycle or set the default output or mic** (all roles)
  - **display mode** (extend / screen 1 / screen 2 / duplicate) and **rotate a monitor** (landscape ↔ portrait)
  - run programs, scripts and URLs, key combos and typed text
- **On-screen display:** a Windows 11-style flyout. It updates in place while you spin the knob.

![OSD](docs/osd.png)

- **Settings page** at `http://127.0.0.1:7350/` (double-click the tray icon; right-click for the menu). Press a key on the pad and it is selected on the page. Every action has a Test button.

Native AOT, raw Win32, about 3 MB, no runtime. It idles at 0% CPU and wakes only on a key press or a config change.

## Install
Needs the .NET 11 SDK and the Visual Studio "Desktop development with C++" workload (for Native AOT).

```powershell
.\install.ps1                                         # build, install to %LOCALAPPDATA%\Dial, start with Windows
& "$env:LOCALAPPDATA\Dial\Dial.exe" --pad apply       # one time: back up the keymap, then map the pad to F13-F20
```

`--pad apply` saves the current keymap and macros to `%APPDATA%\Dial\pad-backup-<time>.json` before it writes
anything. To undo it, run `Dial.exe --pad restore <that file>`. `Dial.exe --pad dump` shows what the pad sends now.
`uninstall.ps1` removes the app, and `-Purge` also removes the settings.

> Windows Defender may flag a freshly built, unsigned `Dial.exe` as `Behavior:Win32/Persistence.A!ml` when it adds
> itself to startup. It is a false positive for any unsigned app with a keyboard hook and a Run key. Allow it in
> Windows Security > Protection history.

## Keys
| Pad | Sends | Default |
|---|---|---|
The knob sits on top and the four keys are in a row below it, numbered left to right.

| Pad | Sends | Default |
|---|---|---|
| Key 1 | F16 | Play/pause (hold: mic mute) |
| Key 2 | F15 | Rotate screen 1 (hold: screen 2) |
| Key 3 | F14 | Extend |
| Key 4 | F13 | Screen 1 only |
| Knob press | F17 | Modifier while held, see below |
| Knob right / left | F18 / F19 | Volume ±2 |
| Hold knob + Key 1 / 2 / 3 / 4 | | Mute / next output / next mic / screen 2 only |
| Hold knob + turn | | Next / previous track |
| Hold Key 1 + turn | | Volume of the app in front ±4 |

If a drawn key is not the one you pressed, use **Identify a key** on the settings page.

## Config
The config file is `%APPDATA%\Dial\config.json`. Saving it applies the change immediately, and the settings page writes the same file. `swallow: true` (the default)
hides F13–F24 from other apps. With `swallow: false`, Dial uses raw input filtered to the pad, and the keys also
reach the focused app.

## License
MIT
