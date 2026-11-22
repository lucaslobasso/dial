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
  - **key lock** (`lock`, target `on` / `off` / `toggle`), see below
- **On-screen display:** a Windows 11-style translucent flyout. It updates in place while you spin the knob.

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

## Key lock
For games: `Dial.exe --lock on|off|toggle|status` (or the `lock` action) makes the running Dial block keys you hit
by accident. While locked:
- **Win** (left and right) does nothing: no Start menu, no Win+ shortcuts.
- **Alt+Tab**, Shift+Alt+Tab and **Alt+Esc** are blocked.
- **Ctrl+Esc** is the window switcher instead: tap it for the previous window, or hold Ctrl and tap Esc to cycle
  (add Shift to go back). It never opens Start. Ctrl+Shift+Esc still opens Task Manager.

Only physical keys are affected; the pad and Dial's own key combos keep working. The lock lives in memory only, so
restarting Dial always unlocks. Right-click the tray icon > **Unlock keys** is the escape hatch.

`--lock` talks to the running copy over its local settings server (the port from the config) and prints `locked`
or `unlocked`. Exit code 0 means the running Dial answered, 1 means no Dial answered or the argument was wrong. Dial
is a GUI app, so in PowerShell wait for it with `Start-Process -Wait -PassThru` (or pipe: `Dial.exe --lock on | Out-Null`).

## Config
The config file is `%APPDATA%\Dial\config.json`. Saving it applies the change immediately, and the settings page writes the same file. `swallow: true` (the default)
hides F13–F24 from other apps. With `swallow: false`, Dial uses raw input filtered to the pad, and the keys also
reach the focused app.

`accent` colours the OSD volume bar and the settings page highlights: `"system"` (the default) follows the Windows
accent colour live (a light shade on dark theme, a dark one on light theme, picked for at least 3:1 contrast),
`"violet"` is Dial's own, and `"#rrggbb"` is any colour. It is also in the settings drawer.

## Icons and fonts
The tray icon, `src/dial.ico` and the settings page favicon are one badge: a ring with a tick (the knob marker) on a
dark disc. The tray icon is drawn at runtime at the taskbar's icon size (with a thin rim on a dark taskbar);
regenerate the `.ico` with `python tools/make-icons.py`. The settings page and the OSD use
[Fira Code](https://github.com/tonsky/FiraCode) (SIL OFL 1.1, license in `src/web/fonts/OFL.txt` and
`src/web/transit/fonts/OFL.txt`), embedded in the exe. The OSD's `DialFiraCode-Medium.ttf` / `DialFiraCode-Retina.ttf` are the official hinted 6.2 fonts subset to the
page's characters and renamed ("Dial Fira Code ...") so an installed Fira Code can't replace them; the OFL has no
reserved font name, so renaming is allowed.

## Settings page style
The settings page uses [transit-ui](https://github.com/lucaslobasso/transit-ui) (private), the design system of
Terminal, Station and Line: its tokens, Fira Code with ligatures, base components and an opt-in light theme, vendored
into `src/web/transit/` (do not edit those files). Re-sync after a transit-ui change, with both repos side by side in
`Documents\GitHub`:

```sh
node ../transit-ui/sync.mjs dial            # from the dial repo
node ../transit-ui/sync.mjs dial --check    # fails when src/web/transit drifted
```

Dial's accent is not transit's: it follows the Windows accent at runtime, with violet as the fallback.

## License
MIT
