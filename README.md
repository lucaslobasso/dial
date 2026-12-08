# Dial

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Release](https://img.shields.io/github/v/release/lucaslobasso/dial)](https://github.com/lucaslobasso/dial/releases)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-lightgrey.svg)](#requirements)
[![Native AOT](https://img.shields.io/badge/.NET-Native%20AOT-512bd4.svg)](#how-it-works)

![The Dial settings page: the pad drawn with its knob and four keys, and the action chosen for Key 1](docs/settings.png)

A small Windows tray app for the **DOIO 4-key + knob macropad** (QMK firmware with VIA, USB `FEED:6060`). Dial turns the pad's keys into actions you pick on a settings page: volume, media, switching the sound device, display modes, programs, key combos and more, with an on-screen display for each one. It replaces the usual VIA macros + PowerToys + sound-switcher chain with one tiny app.

- **Gestures and chords.** Tap, hold and double-tap on every key, plus chords (hold one key, press another). Turning the knob while pressing it is just the chord `F16+F18`.
- **Per-app profiles.** Bindings follow the app in front; a key a profile leaves unset falls back to the default profile.
- **A real on-screen display** that updates in place while you spin the knob, and (installed from source) shows over fullscreen games.
- **Light.** Native AOT, raw Win32, about 3 MB, no runtime. 0% CPU until you press a key.

**[Requirements](#requirements) · [Install](#install) · [Set up the pad](#set-up-the-pad) · [Keys](#keys) · [Actions](#actions) · [Configuration](#configuration) · [How it looks](#how-it-looks) · [Key lock](#key-lock) · [Command line](#command-line) · [Troubleshooting](#troubleshooting) · [Uninstall](#uninstall)**

## Requirements

- Windows 10 or 11, x64.
- A DOIO 4-key + knob pad with QMK/VIA firmware (USB id `FEED:6060`). Another pad with the same raw-HID VIA protocol may work if you change `vid` / `pid` in the [config](#configuration), but only this one is tested.
- Nothing else for the release download. To build from source: the [.NET 11 SDK](https://dotnet.microsoft.com/download) and the Visual Studio **Desktop development with C++** workload (Native AOT uses the MSVC linker; Build Tools are enough).

## Install

Two ways. Both end with the same app; they differ in whether the on-screen display can draw over fullscreen games.

### Option A: download (quickest)

1. Download `Dial-<version>-win-x64.zip` from the [latest release](https://github.com/lucaslobasso/dial/releases/latest) and extract it somewhere permanent, for example `%LOCALAPPDATA%\Programs\Dial`.
2. Double-click `Dial.exe`. A dial icon appears in the tray; double-click it for the settings page.
3. To start it with Windows, press `Win+R`, type `shell:startup` and drop a shortcut to `Dial.exe` there.
4. [Set up the pad](#set-up-the-pad).

The download is a normal, unsigned exe, so the on-screen display is an ordinary topmost window: it shows over windows and borderless games but not over fullscreen games. For that, use option B.

### Option B: build from source (also shows the OSD over fullscreen games)

```powershell
git clone https://github.com/lucaslobasso/dial
cd dial
.\install.ps1     # build, sign, install to %ProgramFiles%\Dial (one UAC prompt), start with Windows
```

`install.ps1` needs the .NET SDK and C++ workload above. It also takes `-NoAutostart`. What it does, and the one trade-off to know about, is explained in [Fullscreen games (UIAccess)](#fullscreen-games-uiaccess).

> Windows Defender may flag a freshly built or downloaded `Dial.exe` as `Behavior:Win32/Persistence.A!ml` when it adds itself to startup. It is a false positive for an app with a keyboard hook and a Run key. Allow it in Windows Security > Protection history.

## Set up the pad

The pad ships sending keys of its own. Dial wants it to send F13 to F20, which no other app uses. Do this once:

```powershell
# option B (installed to Program Files, see "Running Dial.exe from a script")
(Start-Process "$env:ProgramFiles\Dial\Dial.exe" '--pad', 'apply' -Wait -PassThru).ExitCode
# option A
.\Dial.exe --pad apply
```

`--pad apply` first saves the pad's current keymap and macros to `%APPDATA%\Dial\pad-backup-<time>.json`, then writes the new keymap and checks it. To undo it, run `Dial.exe --pad restore <that file>`. `Dial.exe --pad dump` shows what the pad sends now. Dial does the VIA-protocol writes itself: you do not need the VIA app.

Layer 0 becomes F13 to F20 and layers 1 to 3 stay transparent. The pad's own layer key is replaced: the knob press now sends F17 and acts as a modifier for chords.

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

Everything is changeable on the settings page; this table is the default setup.

## Actions

Pick one per gesture (tap, hold, double) on the settings page, or write it in the [config](#configuration).

| Action (`type`) | Fields | What it does |
| --- | --- | --- |
| `media` | `target`: `playPause`, `next`, `prev`, `stop` | media keys |
| `volume` | `step` (percent, negative = down), `target`: empty = master, `@foreground` = the app in front, or a process name | change the volume |
| `mute` | `target` as for `volume` | toggle mute |
| `micMute` | | toggle the default microphone's mute |
| `audioCycle` | `flow`: `render` (output) or `capture` (mic); `list`: device name parts to cycle through, empty = all active devices | next sound device (all roles) |
| `audioSet` | `flow`, `target`: part of a device name | switch to one device |
| `display` | `target`: `extend`, `internal` (screen 1 only), `external` (screen 2 only), `clone` | display mode |
| `displayCycle` | `list` of modes | cycle display modes |
| `rotate` | `target`: monitor number or name part; `list`: orientations (`"0"`, `"90"`, `"180"`, `"270"`) | rotate a monitor, e.g. landscape and portrait |
| `run` | `target`: exe, file, URL or `.lnk`; `args` | start something |
| `keys` | `target`: a combo such as `ctrl+shift+esc`, `win+v` | send a key combo |
| `text` | `target`: the text | type text |
| `lock` | `target`: `on`, `off`, `toggle` | [key lock](#key-lock) |
| `none` | | does nothing; in an app profile it blocks the default profile's binding |

Every action also takes an optional `label`, shown in the on-screen display instead of its own message. Each action has a **Test** button on the settings page.

## Configuration

Most people never need the file: the settings page ([http://127.0.0.1:7350/](http://127.0.0.1:7350/), by double-clicking the tray icon, or `Dial.exe --settings`) writes it. The file is `%APPDATA%\Dial\config.json` (tray menu: **Open config file**). Saving it, from the page or by hand, applies at once.

| Key | Default | What it does |
| --- | --- | --- |
| `vid`, `pid` | `"FEED"`, `"6060"` | USB ids of the pad (hex). Only keys from this device trigger actions |
| `osd` | `true` | show the on-screen display after an action |
| `swallow` | `true` | hide F13 to F24 from other apps, so the pad's keys never reach the focused window. With `false`, Dial reads raw input filtered to the pad and the keys also reach the app |
| `accent` | `"system"` | colour of the volume bar and the page highlights: `"system"` follows the Windows accent colour (picked for contrast on dark or light), `"violet"` is Dial's own, `"#rrggbb"` is any colour |
| `holdMs` | `450` | how long a press counts as a hold |
| `doubleMs` | `250` | the window for a second tap to count as a double-tap |
| `port` | `7350` | local port of the settings page (`127.0.0.1` only) |
| `names` | `Key 1` ... | friendly names for keys (`"F16": "Key 1"`), used on the page and in the OSD |
| `profiles` | one `Default` profile | list of profiles, below |

A profile is `{ "name": "...", "apps": ["spotify"], "keys": { ... } }`. `apps` are process names without `.exe`; the first profile whose `apps` contains the app in front wins, and a profile with no `apps` is the default. `keys` maps `"F16"` or a chord `"F17+F14"` (hold F17, press F14) to `{ "tap": {...}, "hold": {...}, "double": {...} }`, each an [action](#actions). For example:

```json
{
  "name": "Browser",
  "apps": ["chrome", "msedge", "firefox"],
  "keys": {
    "F16": { "tap": { "type": "keys", "target": "ctrl+w", "label": "Close tab" } },
    "F15": { "tap": { "type": "keys", "target": "ctrl+shift+t", "label": "Reopen tab" } }
  }
}
```

The file allows comments and trailing commas. **Reset to defaults** on the page restores the default bindings.

## How it looks

| | |
| --- | --- |
| ![Cycle audio device with two devices checked, in the order they are used](docs/settings-audio.png) | ![A Browser profile on the light theme, with its apps and a key combo](docs/settings-light.png) |
| Choosing which sound devices a key cycles through (an unchecked list cycles through all of them) | A per-app profile; the page follows the Windows light or dark theme |

The on-screen display: a translucent flyout that updates in place while you turn the knob.

![The volume flyout](docs/osd.png) ![A text flyout](docs/osd-text.png)

Press a key on the pad and it is selected on the page; **Identify a key** does the same when a drawn key is not the one you pressed.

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
or `unlocked`. Exit code 0 means the running Dial answered, 1 means no Dial answered or the argument was wrong.
Run it with `Start-Process -Wait -PassThru` and read `.ExitCode` (see
[Running Dial.exe from a script](#running-dialexe-from-a-script)); `&` and pipes fail with error 740.

## Command line

| Command | |
| --- | --- |
| `Dial.exe` | start the tray app (a second copy just opens the settings page of the first) |
| `Dial.exe --settings` | start it and open the settings page |
| `Dial.exe --lock on\|off\|toggle\|status` | key lock on the running copy, see [Key lock](#key-lock) |
| `Dial.exe --pad dump` | print what the pad sends now |
| `Dial.exe --pad backup <file>` | save the pad's keymap and macros |
| `Dial.exe --pad apply [backup file]` | back up, then map the pad to F13 to F20 |
| `Dial.exe --pad restore <file>` | put a backup back |
| `Dial.exe --version` | print the version |

### Running Dial.exe from a script
Dial asks for UIAccess (below), and Windows refuses to start such an exe with `CreateProcess` from a normal
process (error 740, "requires elevation"). PowerShell's `& Dial.exe ...` and pipes (`Dial.exe ... | Out-Null`) use
`CreateProcess`, so they fail. Use `Start-Process` (ShellExecute), the Start menu or the Run key instead:

```powershell
$p = Start-Process "$env:ProgramFiles\Dial\Dial.exe" '--lock', 'on' -Wait -PassThru -WindowStyle Hidden
$p.ExitCode
```

Dial is a GUI app, and the command-line modes write their text to the console they are started from. Started
through `Start-Process`, that text may not show up (`-RedirectStandardOutput` would need `CreateProcess` again), so
scripts should rely on the exit code. To read the output of `--pad dump` and the like, use a test build without
UIAccess (`dotnet publish src/Dial.csproj -c Release -p:UiAccess=false -o out`, then `.\out\Dial.exe --pad dump | Out-Host`).

## Fullscreen games (UIAccess)
The OSD is a topmost window, and fullscreen games cover normal topmost windows. So Dial's manifest asks for
`uiAccess="true"`: Windows then puts its windows in a higher z-band (the one the on-screen keyboard and Magnifier
use), above fullscreen games. Windows grants that only to an exe that is

- **signed** with a certificate that chains to a root in the machine's trusted roots, and
- **run from a secure folder** (Program Files or Windows).

`install.ps1` does both. As you, it builds Dial, creates (once) a self-signed code-signing certificate
`CN=Dial Local Code Signing` in your certificate store (`Cert:\CurrentUser\My`, private key non-exportable, valid
10 years) and signs `Dial.exe` with it. Then one UAC prompt runs the admin part: it adds the public certificate (no
private key) to `LocalMachine\Root` and `LocalMachine\TrustedPublisher` if it is not there yet, stops the installed
Dial and copies the signed exe to `%ProgramFiles%\Dial`. Last, it checks that the installed signature is `Valid`,
updates the Run key and the Start menu shortcut and starts Dial.

**The trade-off:** your machine now trusts a root certificate whose private key sits in your Windows user profile.
The key can't be exported, but anything that runs in your session could use it to sign code that this machine
trusts. If you no longer want that, run `.\uninstall.ps1 -RemoveCert`: it removes the certificate from the
machine stores and deletes the key (the next install makes a new one).

**The limit:** games in legacy **exclusive fullscreen** (fullscreen optimizations turned off, or old Direct3D 9
exclusive mode) own the display, and nothing can draw over them, UIAccess included. Borderless and
"fullscreen optimized" games (the Windows 10/11 default) show the OSD.

Every build has to be signed again: Windows won't start an unsigned or modified UIAccess exe ("A referral was
returned from the server"). Re-run `install.ps1` after a change.

## Update

Option A: download the new zip and replace `Dial.exe` (quit Dial from the tray menu first). Option B: `git pull` and run `.\install.ps1` again (installing over 0.3.4 or older removes the old `%LOCALAPPDATA%\Dial` copy). Your settings in `%APPDATA%\Dial` stay.

## How it works

Dial reads the pad's F13 to F20, either with a low-level keyboard hook (`swallow: true`) or with raw input filtered to the pad's USB id. A small engine turns presses into taps, holds, double-taps and chords, picks the profile of the app in front, and runs the action on a worker thread. The page is a local web page served on `127.0.0.1` from inside the exe, with live updates over server-sent events; the OSD is a layered window painted with GDI+. Pad setup talks VIA raw HID directly. Nothing leaves your PC.

## Troubleshooting

- **The page says "Pad not found".** Check that the pad is plugged in and that `vid` / `pid` match it. After a pad reset or a firmware change, run `Dial.exe --pad apply` again.
- **Keys do nothing, or do something else.** Run `Dial.exe --pad dump` to see what the pad sends; it should be F13 to F20. Use **Identify a key** on the page if a drawn key is not the one you press.
- **The pad's keys reach another app (an F-key shows up in a game or editor).** Keep `swallow` on `true`.
- **The OSD is hidden by a game.** Fullscreen games cover normal topmost windows. Build from source (option B) for the UIAccess build; legacy exclusive fullscreen still hides it.
- **"A referral was returned from the server" when starting Dial from Program Files.** The exe is not validly signed any more (you changed or rebuilt it). Run `.\install.ps1` again.
- **Error 740 when starting `Dial.exe` from PowerShell.** See [Running Dial.exe from a script](#running-dialexe-from-a-script).
- **Something went wrong.** The tray menu has **Open log**.

## Uninstall

Option B: `.\uninstall.ps1` removes the app, `-Purge` also removes the settings, and `-RemoveCert` also removes the signing certificate. Option A: quit Dial from the tray menu, delete its folder and the startup shortcut. If you want the pad's original keymap back, run `Dial.exe --pad restore <backup file>` first (the backups are in `%APPDATA%\Dial`).

## Contributing

```powershell
dotnet publish src/Dial.csproj -c Release -p:UiAccess=false -o out    # test build: unsigned, no UIAccess, runs from anywhere
```

Test with `DIAL_DIR=<folder>` (own config and log, its own port) so a test copy never touches your real settings; see [CLAUDE.md](CLAUDE.md) for the layout, the test switches and the gotchas. The settings page uses a design-system stylesheet vendored into `src/web/transit/`; do not edit those files by hand.

## Icons and fonts
The tray icon, `src/dial.ico` and the settings page favicon are one badge: a ring with a tick (the knob marker) on a
dark disc. The tray icon is drawn at runtime at the taskbar's icon size (with a thin rim on a dark taskbar);
regenerate the `.ico` with `python tools/make-icons.py`. The settings page and the OSD use
[Fira Code](https://github.com/tonsky/FiraCode) (SIL OFL 1.1, license in `src/web/fonts/OFL.txt` and
`src/web/transit/fonts/OFL.txt`), embedded in the exe. The OSD's `DialFiraCode-Medium.ttf` / `DialFiraCode-Retina.ttf` are the official hinted 6.2 fonts subset to the
page's characters and renamed ("Dial Fira Code ...") so an installed Fira Code can't replace them; the OFL has no
reserved font name, so renaming is allowed.

## License

[MIT](LICENSE) © Lucas Lobasso
