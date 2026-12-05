# AI CreditPulse for Windows 11

A native Windows 11 tray agent that shows how much AI credit is left across the
same nine providers as the macOS menu-bar app.

- **Tray gauge** — green / amber / red / grey icon reflecting the worst visible
  provider. Left click opens the compact flyout (the macOS dropdown), right click
  opens the menu, double click opens the main window.
- **Taskbar presence** — the main window has a normal taskbar button, a status
  dot overlaid on it, and jump-list tasks for *Open dashboard*, *Refresh now* and
  *Quit*. Right-click the running button and choose **Pin to taskbar** if you
  want the window one click away; Windows does not permit apps to pin themselves.
- **Main window** — combined balance, one status row per provider, show/hide
  ticks, per-row credential editors, custom URL providers, and General settings.
- **Limit notifications** (General, off by default) — one notification per reset
  window when a shown provider reaches a limit, empties a paid balance or hits
  90% of a window.
- **Keep on taskbar** (General, off by default) — closing the window minimises it
  instead of hiding it, so the taskbar button, overlay and jump list stay visible.
- **Light, dark and high contrast** follow Windows live; the tray icon is drawn at
  the exact small-icon size for the display scaling.
- **Single instance** — a second launch forwards `--open` / `--refresh` / `--quit`
  to the running agent instead of creating a second tray icon.
- **Per-user installer** — a single Setup `.exe` with an uninstaller registered in
  Settings → Apps → Installed apps. No administrator rights required.

## Build

Requirements: .NET 10 SDK (pinned by `global.json`), and NSIS 3 (`makensis`)
for the installer.

On Windows:

```powershell
winget install Microsoft.DotNet.SDK.10
winget install NSIS.NSIS
powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

On Linux/CI (cross-builds the Windows EXE and installer):

```bash
export PATH="$HOME/.dotnet:$PATH"
./scripts/build.sh
```

Outputs:

| File | Purpose |
|---|---|
| `dist/publish/` | Self-contained ReadyToRun app folder (win-x64, ~258 files) |
| `dist/install-manifest.txt` | Every installed file; upgrade/uninstall delete exactly these |
| `dist/AI-CreditPulse-Setup-0.2.0.exe` | Installer + uninstaller (~48 MB) |
| `dist/SHA256SUMS-0.2.0.txt` | Checksums |

`dist/` is not tracked by git; release binaries belong in GitHub Releases.

A GitHub Actions workflow (`.github/workflows/windows.yml`) runs the same build
on `windows-latest`, then `scripts/ui-selftest.ps1` (`AICreditPulse.exe
--selftest`: main window with every editor expanded, the flyout, all three
palettes, failing on any WPF binding error; it uses a throwaway data folder),
then `scripts/installer-smoke.ps1`: a silent install into a
chosen folder, an upgrade over a running agent, and an uninstall that must leave
the user's own files in that folder untouched. It uploads the Setup EXE as an
artifact. NuGet audit covers transitive packages and any vulnerability warning
fails the build.

The Core smoke suite is part of the build and can be run alone:

```bash
dotnet run --project tests/AICreditPulse.Core.Smoke -c Release
```

It uses a temporary `.env` and home folder, and canned provider responses, so it
never touches the real key file, real CLI logins or the network. The 78 checks
cover the env-store round trip, no-clobber rule and change events, the cache
rules (including the billable Z.ai probe), status thresholds, left/used
semantics, JSON paths, safe error vocabulary, custom-provider persistence,
adapter fixtures for OpenRouter and DeepSeek, the legacy-folder migration and the
registry.

## Install / uninstall

Run `AI-CreditPulse-Setup-0.2.0.exe`. It installs for the current user into:

```
%LOCALAPPDATA%\Programs\AI CreditPulse
```

If you choose a different folder, the installer creates its own
`AI CreditPulse` subfolder inside it.

The installer can add Start menu / desktop shortcuts and a "Start with Windows"
Run-key entry. It registers this uninstall entry:

```
HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\AICreditPulse
```

Uninstall from **Settings → Apps → Installed apps → AI CreditPulse → Uninstall**,
or run `%LOCALAPPDATA%\Programs\AI CreditPulse\Uninstall.exe`. The uninstaller
asks the agent to quit, removes shortcuts and the Run key, deletes exactly the
files listed in `install-manifest.txt` (folders only if they are then empty), and
asks whether to also delete `%LOCALAPPDATA%\AI CreditPulse` (keys, custom
providers and preferences). Silent install/uninstall: `Setup.exe /S` and
`Uninstall.exe /S`; a silent uninstall always keeps your keys.

The build is **not code-signed** yet. SmartScreen will show "Windows protected
your PC", and PCs with Smart App Control on will refuse to run it. Releases need
signing first (Microsoft Artifact Signing, or an OV certificate; EV no longer
skips the SmartScreen warning). See the proposal for the release pipeline.

## Where state lives

```
%LOCALAPPDATA%\AI CreditPulse\.env                  API keys (one KEY=VALUE per line)
%LOCALAPPDATA%\AI CreditPulse\custom_providers.json custom URL providers
%LOCALAPPDATA%\AI CreditPulse\settings.json         refresh interval, visibility, launch flags
%LOCALAPPDATA%\AI CreditPulse\error.log             only if an unhandled UI error occurred
```

`.env` and `custom_providers.json` are written atomically and inherit the
per-user profile ACL; the app also applies an explicit current-user-only DACL on
Windows where the API permits it. The format is the same `KEY=VALUE` file as
macOS, so an existing key file can be copied across.

Credential discovery is read-only and mirrors the macOS ladder where Windows has
the same stores:

| Provider | Local sources read on Windows |
|---|---|
| Claude | `CLAUDE_CONFIG_DIR` or `%USERPROFILE%\.claude` → `.credentials.json`; Windows Credential Manager `Claude Code-credentials`; `CLAUDE_CODE_OAUTH_TOKEN` |
| Codex | `CODEX_HOME` or `%USERPROFILE%\.codex` → `auth.json` |
| OpenCode | `%USERPROFILE%\.local\share\opencode\opencode.db` (read-only SQLite), `auth.json`; `APPDATA%\opencode\auth.json` |
| CommandCode | `COMMAND_CODE_API_KEY`, `%USERPROFILE%\.commandcode\auth.{json,local.json,staging.json}` |
| Z.ai | `%USERPROFILE%\.zcode\cli\config.json`, OpenCode auth/config, `.env` aliases |
| Nous | `.env`, Hermes `auth.json` under `HERMES_HOME` / `HERMES_PROFILE_HOME` / `%USERPROFILE%\.hermes` |
| DeepSeek / OpenRouter / ILMU | `.env` keys or console cookie |

The macOS login keychain and `security` CLI are replaced by a read-only
Credential Manager lookup for Claude. No provider store is written.

## Troubleshooting

- **The tray icon is hidden in the overflow** — Windows 11 hides new tray icons
  by default. Click the `^` chevron and drag AI CreditPulse onto the taskbar, or
  use Settings → Personalization → Taskbar → Other system tray icons.
- **Nothing appears after signing in** — "Start with Windows" is optional and
  intentionally starts silently. Open the app from the Start menu, or tick
  General → *Pop up this window at launch* / clear *Stay hidden…*.
- **Start with Windows no longer works** — Windows Settings → Apps → Startup may
  have disabled the Run entry. Re-enable it there, or toggle it in the app's
  General section; the app reads `StartupApproved` so the checkbox reflects the
  real state.
- **SmartScreen says "Windows protected your PC"** — expected for the unsigned
  developer build. Use *More info → Run anyway* only if you trust the file and
  its SHA-256 matches `dist/SHA256SUMS-0.2.0.txt`; production builds should be
  Authenticode-signed.
- **A row is grey "unconfigured"** — no usable credential is present. Open the
  row's gear, paste the key, or hide the row. ILMU needs the `ilmu_session`
  cookie, not an `sk-…` key. OpenCode/Codex/CommandCode can reuse their local CLI
  login.
- **A key you just saved in `.env` doesn't show** — the file watcher hot-reloads,
  drops the cached answers for exactly the providers whose keys changed, and
  refreshes. Other providers keep their two-minute cache, and the Z.ai PAYG
  check (a billable 1-token call) keeps its 15-minute cache even through
  *Refresh statuses*. The footer button *Open .env* opens the file.
- **Tray/DPI issues** — the manifest is PerMonitorV2. The flyout is placed
  against the taskbar edge of the monitor you clicked, inside its work area; if
  it ever appears in the wrong place after a display change, click the icon
  again. Please report it with your monitor layout and scaling.

## Project shape

```
windows/
  AI-CreditPulse.sln
  src/AICreditPulse.Core/          provider contracts, 9 adapters, HTTP cache, .env, custom providers
  src/AICreditPulse.App/           WPF shell: tray, flyout, main window, taskbar, startup
  tests/AICreditPulse.Core.Smoke/  headless 78-check suite (runs on Linux and Windows)
  installer/AI-CreditPulse.nsi     NSIS per-user Setup + Uninstall
  scripts/build.sh / build.ps1     cross-build / Windows build (+ install manifest)
  scripts/installer-smoke.ps1      CI: silent install / upgrade / uninstall checks
  scripts/ui-selftest.ps1          CI: runs AICreditPulse.exe --selftest
  scripts/gen_icons.py             tray/app/overlay icons from the macOS brand art
  dist/                            generated EXE and Setup package
```

For the design rationale, alternatives considered, Windows-specific constraints
and the remaining release work, see
[`../docs/WINDOWS-PORT-PROPOSAL.md`](../docs/WINDOWS-PORT-PROPOSAL.md).

## Next steps

The open work (Windows desktop QA, signing, and the R2/R3 items) is tracked in
one place: [`../docs/WINDOWS-PORT-PROPOSAL.md`](../docs/WINDOWS-PORT-PROPOSAL.md),
§15. Until the QA pass and signing are done, the build is a preview and should
not be installed on anyone else's machine.
