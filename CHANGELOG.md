# Changelog

All notable changes to **AI CreditPulse** are documented here.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versioning is [SemVer](https://semver.org/) (pre-1.0, so 0.x is allowed to
break).

## [Unreleased — Windows 0.2.0 preview]

First Windows 11 build of AI CreditPulse: a .NET 10 LTS / WPF tray agent
alongside the existing macOS app. **Preview, not released:** it has not yet run
on a Windows desktop and is unsigned. Do not distribute it until the Windows QA
pass and signing are done (see `docs/WINDOWS-PORT-PROPOSAL.md` §15).

### Added
- **Tray gauge + flyout** — the same green / amber / red / grey worst-status
  gauge and combined balance, with a compact flyout on left click, a context menu
  on right click, and double-click to open the main window.
- **Taskbar integration** — a normal taskbar button with a status-dot overlay and
  jump-list tasks for Open dashboard / Refresh now / Quit. Windows 11 has no
  supported third-party taskbar widget API, so these are the documented surfaces.
- **Main window** — live provider rows, per-row show/hide ticks and credential
  editors, custom URL providers, refresh interval, Start with Windows, and the
  launch-visibility options.
- **All nine provider adapters** ported 1:1 from the macOS Core layer: Claude,
  Codex, OpenRouter, DeepSeek, Z.ai/GLM, OpenCode, CommandCode, Nous and ILMU.
  Windows credential ladders use `%USERPROFILE%` CLI stores, a read-only
  Credential Manager lookup for Claude, and a read-only OpenCode v2 SQLite read.
- **`.env` store** at `%LOCALAPPDATA%\AI CreditPulse\.env` with atomic writes,
  single-line value sanitization, no-clobber empty writes, hot reload and a
  current-user-only DACL where Windows permits it. The macOS file format is
  preserved, so an existing key file can be copied across.
- **Custom providers** — the same JSON schema and dot-path reader as macOS, with
  add/edit/delete and key storage in `.env`.
- **Single instance** — a mutex + named pipe forwards `--open`, `--refresh` and
  `--quit` from a second launch to the running agent.
- **Per-user NSIS installer** — no UAC, Start menu / optional desktop shortcuts,
  optional Run-key startup, and a registered uninstaller in Settings → Apps.
  Uninstall can also remove the saved keys/settings. Silent `/S` install and
  uninstall supported.
- **78-check headless Core suite** runnable on Linux and Windows; covers env-store
  round-trip/no-clobber/newline rules, change events, cache rules, status
  thresholds, left/used semantics, date/number normalization, JSON paths, safe
  error vocabulary, custom-provider persistence, canned-response fixtures for
  OpenRouter, DeepSeek and the Z.ai probe, and the registry. It never touches the
  network or the real key file.
- **Installer smoke in CI** — silent install, upgrade over a running agent and
  uninstall on `windows-latest`, checking that the user's own files survive.
- **UI self-test in CI** — `AICreditPulse.exe --selftest` renders the main
  window with every editor expanded and the flyout, cycles the palettes and
  fails on any WPF data-binding error, against a throwaway data folder.
- **Limit notifications** (General, off by default) — when a shown provider
  reaches a limit, empties a paid balance or hits 90% of a window; once per
  reset window, remembered across restarts. Failed fetches never notify.
- **Keep on taskbar** (General, off by default) — closing the window minimises
  it, so the taskbar button, status overlay and jump list stay visible.
- **Windows 11 flyout placement** — the flyout opens against the taskbar edge of
  the monitor that was clicked, centred on the icon and kept inside the work
  area (Hardcodet alone opened it at the cursor).
- **Sharp tray icon** at every scaling (the ICO frame matching the small-icon
  size for the current DPI), reloaded when display settings change.
- **Live light/dark switching and high contrast** (system colours) while the app
  runs; the dark title bar follows.
- **Accessibility** — screen-reader names on the show/hide checkboxes, gear
  buttons, key fields and usage bars.
- **Custom-provider key warning** — the editor says which host receives the key,
  and saving an unencrypted `http://` endpoint asks for confirmation.
- **Proposal and docs** — `docs/WINDOWS-PORT-PROPOSAL.md` records the stack
  decision, alternatives, installer/uninstaller design, security posture and the
  remaining Windows QA/signing work; `windows/README.md` covers build and data
  paths.

### Fixed (first Windows 11 desktop run)
- **Usage bars never filled:** the bar template lacked `PART_Track`, so WPF did
  not size the fill. The CI self-test now measures it.
- **Monthly caption cut off in the flyout:** the three windows now share the
  width equally.
- **Unticked providers stayed in the flyout** (only dimmed). They now leave it,
  as in the macOS dropdown; tick them again in the main window.

### Fixed (review rev. 2, before any release)
- **Runtime:** retargeted from .NET 8 (out of support since 2026-11-10) to
  .NET 10 LTS (supported to 2028-11-14); the SDK is pinned by `windows/global.json`.
- **OpenRouter** never showed a wallet: the port read the response's `data`
  object one level too deep. A canned-response fixture now covers it.
- **Uninstaller could delete an unrelated folder** (`RMDir /r` on whatever
  directory the user picked). The install path now always ends in
  `\AI CreditPulse`, and upgrade/uninstall delete exactly the files listed in a
  build-generated `install-manifest.txt`; directories are removed only if empty.
- **Vulnerable native SQLite** (CVE-2025-6965 via `SQLitePCLRaw` ≤ 2.1.11):
  pinned `SQLitePCLRaw.bundle_e_sqlite3` 2.1.14 (SQLite 3.54.0). Builds now audit
  transitive packages and fail on any NuGet vulnerability warning.
- **Billable Z.ai probe re-ran on every `.env` touch:** `.env` changes now report
  exactly which keys changed and invalidate only those providers; the probe cache
  survives *Refresh now* and is keyed per credential. A refresh requested while
  another is running is coalesced instead of dropped.
- **Ghost tray icon after upgrade:** the installer asks the agent to `--quit`
  and only falls back to `taskkill` (this user's process only); `--quit` with no
  agent running no longer starts one.
- **Single-file publish** replaced by a ReadyToRun folder publish (no extraction
  to `%TEMP%`); the installer shrank from 64 MB to 48 MB.
- **One folder name**, `AI CreditPulse` (as on macOS), for program files and
  data; a preview's `AI Credit Pulse` data folder is moved on first start.
- `CODEX_HOME` and `CLAUDE_CONFIG_DIR` are honoured for local CLI logins.
- `windows/dist/` is no longer tracked by git; binaries belong in Releases.

### Known limitations
- The Windows-only surface (WPF, Shell_NotifyIcon, jump lists, uninstaller) was
  compiled on Linux but has not yet had a Windows 11 desktop test pass.
- The EXE and installer are unsigned. SmartScreen will warn, and PCs with Smart
  App Control on will refuse to run them, until releases are signed (Microsoft
  Artifact Signing or an OV certificate).
- Only win-x64 is published; ARM64 and MSIX/Store packaging are not configured.

## [Unreleased]

### Added
- **OpenCode local login detection** — the OpenCode row now works without a
  pasted key by reusing the CLI's own sign-in: the v2 SQLite credential store
  (`~/.local/share/opencode/opencode.db`, `credential` table) or the v1
  `~/.local/share/opencode/auth.json`, including OAuth `access` tokens and
  pasted API keys. Expired logins report "run `opencode auth login`" instead
  of the generic "no API key". `.env` keys still win and cycle on 401/403.
  The plan badge now shows the real Go tier (`Go` / `Go Plus` / `Go Teams`)
  and the renewal date from the Console's `/api/go/status`; the usage route
  alone never carried a plan field.
- **CommandCode local login detection** — resolves the sign-in exactly like
  CommandCode itself: `COMMAND_CODE_API_KEY`, then
  `~/.commandcode/auth.json` (plus the `auth.local.json` / `auth.staging.json`
  environment variants). Missing logins now say "run `commandcode login`".
  Browser cookies are deliberately not used: the console session only
  authorizes commandcode.ai's web app, while the billing routes require a
  Bearer token and reject cookie auth.
- **Z.ai / GLM local key detection** — no `GLM_API_KEY` is required when a Z.ai
  key already exists locally: the row reuses `provider.zai.options.apiKey` from
  ZCode (`~/.zcode/cli/config.json`) or the `zai` entry in OpenCode's
  `~/.local/share/opencode/auth.json`. `.env` keys still win; all candidates
  cycle on 401/403.

### Fixed (macOS provider layer, brought in line with the Windows port)
- **Crash after a provider error:** a cached failure (stored as its reason
  string) was force-cast to the success type on the next read inside the
  2-minute TTL, a runtime trap. Opening the dropdown soon after, say, a DeepSeek
  or Nous error crashed the app. The cache now returns the stored failure.
- **Fix-it guidance never shown:** the safe-vocabulary sanitizer did not list the
  adapters' own messages, so "OpenCode login expired — run `opencode auth login`",
  the OpenCode refused/expired key message, "no Command Code login — run
  `commandcode login`" and the two custom-provider errors all displayed as
  "provider data unavailable". They now pass through, and the three login
  messages read idle (grey) instead of red.
- **Billable Z.ai probe:** the 1-token PAYG probe cache now survives *Refresh
  now* and is keyed per credential, so a rotated key is probed again while a
  manual refresh is not charged again.
- **Rotated keys apply immediately:** `.envStoreDidChange` now carries the names
  whose value actually changed (`userInfo["names"]`); only those providers'
  caches are dropped, and nothing is posted for identical rewrites or the
  launch skeleton. Key saves no longer clear every cache.
- **Refreshes are coalesced, not dropped:** a pull requested while another is
  running now runs once afterwards (a key saved mid-pull used to wait for the
  next timer tick).
- **Deleting a custom provider now removes its key:** the old code wrote an
  empty value, which the no-clobber rule ignores. `EnvStore.remove(_:)` deletes
  the line.
- `CODEX_HOME` and `CLAUDE_CONFIG_DIR` are honoured for the Codex and Claude
  Code local logins.
- **App delegate could be freed at launch:** `app.delegate = AppDelegate()`
  assigned a temporary to a weak property (flagged by the compiler). It is now
  held for the whole run.
- **`build_app.sh` failed silently on a clean machine** and could package a
  stale binary; it now asks SwiftPM for the build's own output folder.
- **macOS CI** (`.github/workflows/macos.yml`): builds all targets, runs the
  smoke suite, packages the `.app`, checks its signature and that it launches.

### Security
- Added `SECURITY.md`: credential-source table, read-only guarantees, storage
  rules, network destinations, trust boundary, and the 2026-11-09 Mimosa
  review. The review found **no real secrets** in the working tree or history;
  its two `git-secrets` hits are the deliberately fake smoke-test fixtures
  (`sk-test-1234`, `sk-rotated-5678`, `nous-test-token`).
- Local-login documentation now states explicitly that CLI credential stores
  are read-only and `.env`/`custom_providers.json` are the only files the app
  writes (both mode `600`).

## [0.1.0] — 2026-10-19

First end-to-end release of the menu bar agent.

### Added
- Menu bar gauge (green / amber / red / grey) reflecting the worst status of
  the user's *visible* providers; grey = unconfigured idle.
- Dropdown with combined USD Σ, per-provider rows (plan badge, usage bars,
  safe status copy), show/hide ticks per row, and footer actions
  (Refresh now / Open AI CreditPulse / Quit).
- Main program window: live rows, API-key form with instant save + verified
  per-field ✓ indicator + "N of 8 keys set" counter, General section
  (refresh interval, Launch at login, pop-up-at-launch, stay-hidden-on-restart).
- All 9 provider adapters ported 1:1 from the Hermes Provider Usage Plugin:
  Claude (OAuth + credential ladder), Codex (GO plan), OpenRouter, DeepSeek,
  Z.ai/GLM (quota windows + cached PAYG probe), OpenCode (key cycling),
  CommandCode (three routes, one cache), Nous (profile-first merge), ILMU
  (MYR wallet, pack folding).
- `.env` key store (`~/Library/Application Support/AI CreditPulse/.env`,
  mode 600) with hot reload and change notifications.
- AppKit status item + popover shell with LSUIElement packaging, ad-hoc
  signing, and app icon/brand assets.
- Headless smoke suite (~35 checks) with a **sandboxed** `.env` and a real-
  file checksum guard.
- Project docs: `README.md`, `docs/USER-GUIDE.md`, `docs/DEVELOPER.md`.

### Fixed
- **Invisible menu bar item** (the saga): the shipped gauge PNGs contained
  zero opaque pixels (32×32, 178 bytes, fully transparent). Replaced with
  CoreGraphics-painted 64×64 gauges (ring + sweep + pulse dot, 33% ink), and
  the smoke test now verifies actual pixel ink, so "loadable but empty" images
  can never pass again.
- **Launch crash of installed builds**: `MenubarIcon` resolved icons through
  `Bundle.module`, whose accessor aborts the process (uncatchable fatalError)
  when the SPM resource bundle is absent — the generated `.app` had never
  carried it. Icons now resolve via a manual bundle locator with Bundle.main
  fallback; the build script ships the resource bundle whole.
- **Saved keys disappearing**: multi-line pastes wrapped the one-line
  `KEY=VALUE` format, splitting the file into orphan quote fragments; every
  rewrite then preserved the junk and could eat unlisted keys. Values are now
  sanitized to single lines and orphan fragments are dropped on rewrite.
- **Smoke test destroying user data**: the smoke harness once ran on the real
  shared `.env` path (and deleted it). Tests are now carved into a temp file
  and checksum-verified against the user's file.
- **Builds failing to codesign**: iCloud fileprovider xattrs
  (`fpfs#P`, `FinderInfo`, `provenance`) on freshly written resources inside
  the synced `~/Documents` tree triggered codesign "detritus" errors; the
  build scratch lives outside the synced tree, and Resources get xattr-scraped
  before bundling.
- **Ghost status item on macOS 26/27**: replaced `MenuBarExtra` (whose label
  image never resolved in this stack) with a raw `NSStatusItem` whose
  `NSImage` is set directly and re-tinted on state changes.

### Security / Privacy
- Keys stay in one local mode-600 file; no telemetry; the app talks only to
  the providers' own APIs.

[0.1.0]: ./README.md
