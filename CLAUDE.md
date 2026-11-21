# dial

Native AOT C# (net11.0, raw Win32 P/Invoke + source-generated COM, no WinForms/WPF, no reflection JSON), same skeleton
as taskbar-glance / claude-taskbar. Companion app for the DOIO KB04-style pad (USB FEED:6060, QMK, VIA protocol 9,
4 layers x 8 positions, knob = matrix positions 5/6, no encoder map).

## Layout
- `Program.cs` tray + message loop + CLI (`--pad ...`, `--settings`); `Input.cs` hook / raw input; `Engine.cs` gestures,
  profiles, worker thread (MTA) for actions; `Config.cs` model + defaults + source-gen JSON.
- Modules: `Audio.cs` (Core Audio + IPolicyConfig), `Display.cs` (SetDisplayConfig, ChangeDisplaySettingsEx),
  `Send.cs` (SendInput, ShellExecuteEx), `Osd.cs` (flyout, GDI+), `Pad.cs` (VIA raw HID), `Server.cs` + `web/index.html`
  (TcpListener on 127.0.0.1, Host + X-Dial guards, SSE).

## Build / test
- `dotnet publish src/Dial.csproj -c Release -o out`; `.\install.ps1` installs + Run key + Start menu shortcut.
- `DIAL_DIR=<folder>` isolates config/log (own mutex, may run next to the installed copy; set another `port`).
- `DIAL_DEBUG=1` logs key edges and fires; `DIAL_ACCEPT_INJECTED=1` lets SendInput F13-F24 drive the engine (tests);
  `DIAL_DISPLAY_DRYRUN=1` validates display changes without applying.

## Gotchas
- A WH_KEYBOARD_LL hook that blocks a key also suppresses its raw input (tested), so swallow (hook) and device
  filtering (raw input) are exclusive modes.
- Pad writes go through the raw keymap buffer (0x12/0x13) by position; row/col are unknown. Always back up first.
- Defender ML flagged the fresh unsigned exe as Behavior:Win32/Persistence.A!ml right after install set the Run key.
