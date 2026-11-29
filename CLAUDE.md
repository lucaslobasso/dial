# dial

Native AOT C# (net11.0, raw Win32 P/Invoke + source-generated COM, no WinForms/WPF, no reflection JSON), same skeleton
as taskbar-glance / claude-taskbar. Companion app for the DOIO KB04-style pad (USB FEED:6060, QMK, VIA protocol 9,
4 layers x 8 positions, knob = matrix positions 5/6, no encoder map).

## Layout
- `Program.cs` tray + message loop + CLI (`--pad ...`, `--settings`, `--lock on|off|toggle|status` = POST/GET
  `/api/lock` on the running copy, exit 0 if it answered else 1); `Input.cs` hook / raw input; `Engine.cs` gestures,
  profiles, worker thread (MTA) for actions; `Config.cs` model + defaults + source-gen JSON.
- Modules: `Audio.cs` (Core Audio + IPolicyConfig), `Display.cs` (SetDisplayConfig, ChangeDisplaySettingsEx),
  `Send.cs` (SendInput, ShellExecuteEx), `Osd.cs` (flyout, GDI+), `Pad.cs` (VIA raw HID), `Server.cs` + `web/index.html`
  (TcpListener on 127.0.0.1, Host + X-Dial guards, SSE).

## Icons / fonts
- `TrayIcon.cs` draws the badge (#1F1F1F disc + white ring/tick, like dial.ico and the favicon) with GDI+ at
  SM_CXSMICON for the primary monitor's DPI; a dark taskbar (`SystemUsesLightTheme` 0) adds a 1 px #3A3A3A rim
  (#2E2E2E at 16 px). Program.cs redraws (NIM_MODIFY) on WM_SETTINGCHANGE "ImmersiveColorSet", WM_DPICHANGED,
  WM_DISPLAYCHANGE. `Dial.exe --render-tray-preview <dir>` dumps the PNGs (from a
  `-p:UiAccess=false` build, `| Out-Host`; see Gotchas on launching). Keep the geometry table in sync with
  `tools/make-icons.py` (`src/dial.ico`; 16/20 use whole-pixel strokes at runtime). The favicon is an inline SVG.
- Settings page style = transit-ui (tokens, Fira Code + ligatures, base.css components, light theme), vendored into
  `web/transit/` by `node ../transit-ui/sync.mjs dial` (run from the dial repo; `--repo <worktree>` from transit-ui
  targets a worktree; `--check` = drift). Never edit `web/transit/**`; change transit-ui and re-sync. Dial.csproj
  embeds `web/transit/src/*.css` + `fonts/*.woff2` as `transit/...`; Server.cs serves a fixed whitelist
  (`Vendored`), adding a vendored file means adding it there. index.html links them with relative URLs (fonts, tokens,
  accent, light, base, then its own `<style>`), pins `html { font-size: 11px }` (tokens.css scales with the viewport
  for TVs), uses base `.btn` + `btn-primary/-ghost/-danger/-sm/-icon`, and keeps Dial's own classes off base names
  (`.panel`, `.empty-box`, `.dtoast`, `.checks.inline`; base owns `.card`, `.empty`, `.toast`, `.chips`). Focus fills
  and rings show for `:focus-visible` only (base.css uses `:focus` for TV d-pad). Light theme: transit `light.css`
  (system or `data-theme`, `?theme=light|dark`); Dial-only colours use `light-dark()`. Literal text (inputs, kbd,
  `select`, `.mono`, `.kid`, `.no-liga`) turns ligatures off.
- OSD fonts: `web/fonts/DialFiraCode-Medium.ttf` (500, dark theme, GDI DrawText) and `DialFiraCode-Retina.ttf` (450,
  light theme, GDI+ DrawString AntiAliasGridFit, #222226): official hinted v6.2 TTFs subset with pyftsubset to the
  page woff2's 711 code points and renamed (name IDs 1/4/6 = "Dial Fira Code ...") because the user's installed
  variable Fira Code also exposes "Fira Code Medium" etc. and would shadow them. GDI gets them via
  AddFontMemResourceEx; GDI+ can't see those, so the Retina file also goes into a GDI+ private collection
  (GdipPrivateAddMemoryFont, memory kept alive until exit). Light text is measured with GdipMeasureString so the
  480 px cap + ellipsis (StringTrimmingEllipsisCharacter) match. Glyph icons stay GDI (Segoe Fluent). No ligatures.
- Accent (`Accent.cs`, config `accent` system|violet|#rrggbb): system = AccentPalette (Light3..Dark3 order verified),
  dark theme Light2 (-> Light3), light theme Dark1 (-> Dark2 -> Dark3) while < 3:1 vs the OSD panel and page
  backgrounds; no palette -> DWM AccentColor mixed to white/black; else violet. Refreshed on ImmersiveColorSet,
  WM_DWMCOLORIZATIONCOLORCHANGED (0x320) and config reloads; `/api/status` `accent` + SSE `{"t":"accent"}`; the page
  sets `--accent` / `--on-accent` inline as `light-dark()`, plus `--rt-accent-rgb-dark/-light` that the page CSS maps
  to `--accent-rgb` per theme; `--focus` is derived from `--accent` (transit `accent.css` = violet fallback).
- Tray menu dark mode: uxtheme ordinals 135/133/136 (SetPreferredAppMode, AllowDarkModeForWindow, FlushMenuThemes),
  re-applied on WM_SETTINGCHANGE `ImmersiveColorSet`.

## Build / test
- `dotnet publish src/Dial.csproj -c Release -o out`; `.\install.ps1` builds, signs (`CN=Dial Local Code Signing`,
  CurrentUser\My), then ONE elevated step trusts the public cert (LocalMachine\Root + TrustedPublisher) and copies to
  `%ProgramFiles%\Dial`; then it verifies the signature, removes the legacy `%LOCALAPPDATA%\Dial` exe, sets the Run
  key + Start menu shortcut and starts it. `uninstall.ps1 [-Purge] [-RemoveCert]`.
- Test copies: `dotnet publish src/Dial.csproj -c Release -p:UiAccess=false -o out` (swaps in `app.noui.manifest`
  and defines `NO_UIACCESS`, which also forces a rebuild when switching variants). The default build is uiAccess and
  won't start from `out\` unsigned. Keep `app.manifest` and `app.noui.manifest` identical except `uiAccess`.
- `DIAL_DIR=<folder>` isolates config/log (own mutex, may run next to the installed copy; set another `port`).
- `DIAL_DEBUG=1` logs key edges, fires and key-lock blocks/injections; `DIAL_ACCEPT_INJECTED=1` lets SendInput
  F13-F24 drive the engine and makes unmarked injected keys count as physical for the key lock (tests);
  `DIAL_DISPLAY_DRYRUN=1` validates display changes without applying.

## Gotchas
- A WH_KEYBOARD_LL hook that blocks a key also suppresses its raw input (tested), so swallow (hook) and device
  filtering (raw input) are exclusive modes.
- Key lock (Input.cs, for Game mode): in memory only on purpose (a restart unlocks). The hook is installed while
  locked even with `swallow: false` and never blocks F13-F24, so raw input still sees the pad. Ctrl+Esc injects
  Ctrl up + Alt down + Tab (Ctrl+Alt+Tab would be the sticky switcher), swallows Ctrl repeats, and Ctrl up / unlock /
  exit / resume inject Alt up. Injections carry `Send.Marker` so the hook lets them through.
- Pad writes go through the raw keymap buffer (0x12/0x13) by position; row/col are unknown. Always back up first.
- Defender ML flagged the fresh unsigned exe as Behavior:Win32/Persistence.A!ml right after install set the Run key.
- UIAccess (manifest `uiAccess="true"`, so the topmost OSD sits above fullscreen/FSO games; legacy exclusive
  fullscreen still covers it, nothing can draw there). Windows only starts it when it is Authenticode-signed with a
  cert chaining to LocalMachine\Root AND runs from a secure folder (Program Files): every build must be re-signed
  (unsigned/invalid -> "A referral was returned from the server", 0x8007202B), and a default build in `out\` or
  under a DIAL_DIR test setup won't start (use `-p:UiAccess=false`).
- Launch it with ShellExecute only (`Start-Process`, Explorer, Run key). `CreateProcess` from a medium process
  (PowerShell `&`, pipes, `Process.Start` with UseShellExecute=false, `-RedirectStandardOutput`) fails with 740
  ERROR_ELEVATION_REQUIRED. CLI modes AttachConsole(parent), so their text may not reach a Start-Process caller;
  scripts use the exit code (`Start-Process -Wait -PassThru`, `.ExitCode`). game-mode.ps1 does this for `--lock`.
- A UIAccess token runs one notch above medium integrity: medium processes can't kill it (install/uninstall stop the
  Program Files copy in the elevated step) and UIPI drops their window messages unless allowed with
  ChangeWindowMessageFilterEx (e.g. Explorer's TaskbarCreated). Children Dial starts likely inherit the token.
- OSD = layered window + UpdateLayeredWindow (premultiplied per-pixel alpha, constant alpha for the fade), which is
  what keeps it click-through (WS_EX_LAYERED|WS_EX_TRANSPARENT) and never activated. A DWM system backdrop
  (acrylic/Mica) can't apply to such a window; translucency is done in the bitmap instead (panel ~88% alpha, opaque
  content drawn as coverage masks with grayscale AA, EnableTransparency=0 -> opaque). ClearType text needs an opaque
  background, so don't switch the OSD font back to ClearType quality.
- All DIAL_DIR copies share one mutex (`Local\Dial.Custom`): a second test copy just exits (and pokes the first
  `DialHost` window to open settings). Default config uses the hook (`swallow`), which intercepts the real pad;
  for OSD tests use `"swallow": false` + a bogus `vid`/`pid` and trigger via POST `/api/test`.
- Headless Edge screenshots of the settings page: the http page never settles (SSE) and got force-darkened; render
  index.html from a file with `fetch`/`EventSource` stubbed by the test copy's JSON, one `--user-data-dir` per run.
