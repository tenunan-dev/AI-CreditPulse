# AI CreditPulse — Windows 11 Port Proposal

Status: **rev. 2.2 (2026-12-04): R1, R2 and R3 implemented.** The review in §2
found one platform blocker, two correctness bugs, one installer safety bug and
one vulnerable dependency in the rev. 1 baseline; all are fixed and covered by
tests. Windows CI (`windows-latest`) passes the Core suite and the installer
smoke on real Windows. The build is still unsigned and has not had a human pass
on a Windows desktop, so it must not be distributed yet (§15).

| Rev. | Date | Change |
|---|---|---|
| 1 | 2026-12-03 | Initial proposal + baseline (WPF on .NET 8, NSIS per-user installer) |
| 2 | 2026-12-04 | Review: retarget to .NET 10 LTS, five defects, corrected signing/SmartScreen and tray-placement claims, folder publish instead of single-file, taskbar-presence option, revised plan |
| 2.1 | 2026-12-04 | R1 implemented and verified (see §10, §11) |
| 2.2 | 2026-12-04 | First Windows CI run green; R2 UX items and R3 UI self-test implemented |
| 2.3 | 2026-12-05 | Limit notifications (off by default); macOS CI on a real Mac, which found and led to fixes for `build_app.sh` and the app-delegate lifetime |

## 1. Executive summary

AI CreditPulse is a native macOS menu-bar agent with a small, well-factored data
layer: a provider contract, nine HTTP adapters, a local `.env` store, custom
providers, and status math. The Windows port keeps that layer's behaviour and
rebuilds only the shell.

Recommendation (unchanged in shape, updated in version): **.NET 10 LTS + WPF**,
with a native tray icon, and a **per-user NSIS installer** that registers an
uninstaller in Settings → Apps → Installed apps. It needs no runtime install and
no administrator prompt, and it gives a conventional Setup/Uninstall pair.

Windows 11 does not permit third-party taskbar widgets or desk bands. "Taskbar
access" is delivered through the supported surfaces: a taskbar button with a
status-dot overlay and jump-list tasks, plus the notification-area (tray) gauge
with its flyout. Rev. 2 adds a setting that keeps the taskbar button present even
when the window is closed (§6), because in rev. 1 the button disappeared whenever
the window was hidden.

## 2. Review findings (rev. 2)

Each finding was checked against the code or a primary source, not inferred.

### Blocker — .NET 8 is out of support

.NET 8 and .NET 9 reached end of support on **10 November 2026**; the baseline
was built on .NET 8 after that date. .NET 10 is the current LTS (supported to
14 November 2028). Shipping a new self-contained app on an unpatched runtime is
not acceptable for software that holds API keys.

*Fixed (R1):* the solution targets `net10.0` / `net10.0-windows`, the SDK is
pinned by `windows/global.json`, and CI installs 10.0.x. It builds with 0 warnings
and 0 errors on SDK 10.0.404.

### Bug — OpenRouter row never reads the wallet

`BalanceAdapters.cs` reads `payload["data"]["data"]`. The Swift original reads
`wrapper["data"]["data"]`, where the first `data` is its own `{ok, data}` bundle
wrapper, so the provider field is only **one** level deep. On Windows the
credits and key objects therefore always resolve empty, and the OpenRouter row
reports a failure even with a valid key. *Fixed (R1):* the adapter reads `Value?["data"]`. Five fixture checks cover the
wallet, the unlimited key, an exhausted key limit and a `/credits` 403. Putting
the old line back makes all five fail.

### Bug — installer can delete an unrelated folder on uninstall

The directory page lets the user choose any folder, and the uninstaller runs
`RMDir /r "$INSTDIR"`. If someone installs into an existing folder (for example
`Documents`), uninstall deletes that whole folder. *Fixed (R1):* the install path always ends in `\AI CreditPulse` (directory-page
leave hook, `.onInit` and the install section all enforce it, so `/D=` is covered
too). The build writes `install-manifest.txt`, and upgrade and uninstall delete
exactly those paths, refusing absolute or `..` entries; directories are removed
non-recursively. `installer-smoke.ps1` checks in CI that a file the user put in
the chosen folder survives uninstall.

### Vulnerable dependency — bundled SQLite (CVE-2025-6965)

`Microsoft.Data.Sqlite` pulls `SQLitePCLRaw.lib.e_sqlite3` ≤ 2.1.11, which bundles
a SQLite version with a high-severity memory-corruption advisory
(GHSA-2m69-gcr7-jv3q). The .NET 8 SDK only audits direct packages by default,
which is why rev. 1 reported "0 warnings". The .NET 10 SDK audits transitive
packages and flags it. Our exposure is small, because we run one fixed read-only
query on a local file, but a shipped binary should not carry a known high CVE.

*Fixed (R1):* `Microsoft.Data.Sqlite.Core` 10.0.15 plus
`SQLitePCLRaw.bundle_e_sqlite3` 2.1.14. The shipped `e_sqlite3.dll` reports
SQLite 3.54.0. `Directory.Build.props` sets `NuGetAuditMode=all` and turns
NU1901–NU1904 into errors, so this cannot recur silently.

### Behaviour — forced refreshes defeat the Z.ai probe cache

The Z.ai PAYG check is a **billable** 1-token chat call, cached for 15 minutes on
purpose. Rev. 1 runs a *forced* refresh, which clears all caches, on every `.env`
change. The app's own launch-time skeleton write counts as a change, and so does
every key save, and the file watcher then echoes that save with a second change.
macOS does a non-forced pull on `.env` changes. *Fixed (R1):* `EnvStore` raises `Changed` only with the names whose value
actually changed, so the skeleton write and the watcher's echo raise nothing.
`AppState` invalidates just the providers that read those names and does a
normal refresh. The probe cache entry is sticky (it survives *Refresh now*) and
keyed by a hash of the credential. Refreshes requested mid-refresh are coalesced
instead of dropped. Fixtures check that *Refresh now* triggers no second probe
and that a key change triggers exactly one.

### Inaccurate claims in rev. 1 (now corrected)

| Rev. 1 claim | Reality | Correction |
|---|---|---|
| "EV gives immediate SmartScreen reputation" | Removed by Microsoft in 2024; OV and EV now build reputation the same way | §8 signing plan rewritten |
| Unsigned build ⇒ only a SmartScreen "Run anyway" | On PCs with **Smart App Control** on, unsigned executables are blocked outright | Signing is a release blocker, not polish |
| "Hardcodet anchors the popup to the tray icon using Shell APIs" | It positions the flyout at the **cursor** (`GetCursorPosition`) | §11 risk restated; anchor via `Shell_NotifyIconGetRect` proposed |
| "The UI warns that the key is sent to that endpoint" (custom providers) | No such warning exists | Implement it (§9) |
| Install dir `%LOCALAPPDATA%\Programs\AI Credit Pulse` | Installer uses `…\Programs\AI CreditPulse`; data dir is `AI Credit Pulse` | One name, `AI CreditPulse`, everywhere (§7) |
| Artifact `AICreditPulse-Setup-0.2.0.exe` | Actual name is `AI-CreditPulse-Setup-0.2.0.exe` | §14 fixed |

### Smaller issues found

- **Single-file publish is the wrong shape for an installed app. (fixed in R1)** With
  `IncludeNativeLibrariesForSelfExtract`, the WPF and SQLite native DLLs are
  extracted to `%TEMP%\.net` on first run. That is slower, it is a common
  antivirus heuristic, and AppLocker/WDAC policies that block `%TEMP%` break it.
  An installer already delivers a folder, so publish a normal self-contained
  folder (verified: 272 files, 175 MB uncompressed; the installer stays roughly
  the same size after LZMA) and turn on ReadyToRun for startup time.
- **Hard-kill on upgrade/uninstall. (fixed in R1)** `taskkill /F` leaves a ghost tray icon until
  the user hovers over it. Send `AICreditPulse.exe --quit` first, wait up to 3 s,
  then fall back to `taskkill`.
- **The tray icon is blurry at 100% scaling.** The ICO is loaded at the default
  32 px and then downscaled by the shell. Load the small-icon size for the current
  DPI (`SM_CXSMICON`).
- **The theme is read once.** Switching Windows light/dark while the app runs
  leaves it on the old palette. Subscribe to `SystemEvents.UserPreferenceChanged`.
  High-contrast mode is overridden by the custom control templates; fall back to
  system brushes when `SystemParameters.HighContrast` is set.
- **Accessibility.** Show/hide checkboxes and gear buttons have no
  `AutomationProperties.Name`, so screen readers announce "check box" with no
  label.
- **CLI home overrides are ignored. (fixed in R1)** `CODEX_HOME` and `CLAUDE_CONFIG_DIR` should
  be honoured before the `%USERPROFILE%` defaults (applies to macOS too).
- **Release hygiene. (fixed in R1)** `windows/.gitignore` ignores only `dist/publish/`, so the
  64 MB Setup EXE would be committed. Ignore `windows/dist/` entirely and attach
  binaries to GitHub Releases. The CHANGELOG lists Windows 0.2.0 as released
  although it has never run on Windows; mark it *Unreleased (preview)* until QA
  passes.
- **Tray library maintenance.** Hardcodet.NotifyIcon.Wpf 2.0.1 dates from
  October 2024. It works, but `H.NotifyIcon.Wpf` is actively maintained and
  exposes the icon rectangle. Re-evaluate during the .NET 10 upgrade; it is not
  required.

## 3. What exists on macOS

| Area | macOS implementation | Portability |
|---|---|---|
| Status model | `ProviderResult`, `ProviderRegistry`, `MenubarStatus` | Direct port |
| HTTP/cache/safe errors | `ProviderHTTP.swift` | Direct port to `HttpClient` |
| `.env` store | `EnvStore.swift`, mtime hot reload, no-clobber, 0600 | Direct port; Windows ACL instead of POSIX |
| Nine adapters | `Adapters+M2.swift`, `Adapters+B.swift` | Direct port; credential paths differ slightly |
| Local CLI credential stores | `ModelStore.swift`, macOS keychain fallback | Port file stores; Windows Credential Manager replaces keychain |
| Custom providers | `CustomProviders.swift`, dot-path JSON reader | Direct port; same JSON file format |
| Menu-bar gauge + dropdown | `NSStatusItem` + `NSPopover` + SwiftUI | Tray icon + WPF flyout |
| Main window | AppKit `NSWindow` + SwiftUI | WPF window |
| Launch at login | `SMAppService` | Per-user `Run` key (visible in Settings → Apps → Startup) |
| Packaging | hand-built `.app`, ad-hoc signing, zip/DMG | NSIS Setup `.exe` + `Uninstall.exe` |

## 4. Stack decision

### Recommended: .NET 10 LTS + WPF

- WPF ships in the .NET 10 Windows Desktop framework and publishes
  self-contained; the LTS runtime is supported until November 2028.
- Native tray icon (Shell_NotifyIcon) through a small MIT library, with a WPF
  flyout.
- Native taskbar integration: `TaskbarItemInfo`, jump lists, overlay icons.
- Per-user deployable, with no MSIX/Store requirement and no elevation.
- Cross-builds from Linux/CI with `EnableWindowsTargeting=true` (verified for
  both .NET 8 and .NET 10).

Plan the next runtime move now: .NET 12 LTS is due in November 2027, and .NET 10
support ends in November 2028. Budget one retarget per LTS.

### Alternatives considered

| Option | Why not chosen for this release |
|---|---|
| **WinUI 3 / Windows App SDK** | The most "Windows 11 native" look, but tray support needs an extra package, unpackaged deployment is more involved, and the toolchain is harder to reproduce in cross-platform CI. A credible later upgrade if Store/MSIX becomes a goal. |
| **Avalonia UI** | Good cross-platform story, but a larger dependency surface and less native Windows integration, with no benefit for a Windows-only shell. |
| **Tauri 2 + web UI** | Small binaries, but a WebView2 dependency and a web front end for a desktop agent. |
| **Electron** | Largest memory/disk footprint; unnecessary for a tray agent. |
| **C++/Win32** | Maximum control, highest UI and accessibility cost. |
| **Swift on Windows** | No SwiftUI/AppKit on Windows; the shell would still need Win32 interop and a second toolchain. |
| **Framework-dependent .NET** | Cuts the installer to about 5 MB but requires the .NET Desktop Runtime. Not chosen: a tray agent should not depend on a runtime the user may not have, and self-contained means we control the patch level. Revisit if download size becomes an issue. |

## 5. Architecture

```
AICreditPulse.sln
├─ AICreditPulse.Core          (net10.0, no UI — testable on Linux)
│  ├─ Models/ProviderResult    normalized row + status vocabulary
│  ├─ Models/Norm              JSON number/text/date/reset normalization
│  ├─ Http/ProviderHttp        HttpClient, TTL cache, safe errors
│  ├─ Storage/EnvStore         %LOCALAPPDATA%\AI CreditPulse\.env
│  ├─ Storage/ModelStore       read-only CLI credential discovery + SQLite
│  ├─ Storage/CustomProviders  custom URL providers + dot-path resolver
│  ├─ Providers/*              9 adapters, same routes and rules as Swift
│  └─ ProviderRegistry         concurrent snapshot + worst-status math
├─ AICreditPulse.App           (net10.0-windows, WPF)
│  ├─ Services/TrayController  gauge icon, flyout, menu, notifications
│  ├─ Services/TaskbarService  jump list + overlay status dot
│  ├─ Services/StartupRegistration  HKCU Run key + StartupApproved
│  ├─ Services/SingleInstance  mutex + named pipe for second-launch commands
│  ├─ Services/ThemeManager    light/dark/high-contrast palettes, live switch
│  ├─ ViewModels/*             app state, provider rows, custom editors
│  └─ Views/*                  main window + tray flyout
├─ tests/AICreditPulse.Core.Smoke  headless assertions (Linux + Windows)
├─ tests/AICreditPulse.UI.Smoke    (new) Windows-only UI smoke, see §10
└─ installer/AI-CreditPulse.nsi    Setup + Uninstall
```

### Refresh flow (rev. 2)

1. The timer runs at 2 / 5 / 10 minutes (default 2), matching macOS.
2. **Refresh now** clears the HTTP caches *except* billable probes, which keep
   their own TTL.
3. A `.env` change invalidates only the providers whose keys changed, then runs a
   normal refresh. The app's own writes are not echoed back as external changes.
4. `ProviderRegistry.SnapshotAsync` fans out concurrently; failures stay bounded
   to their row.
5. One snapshot updates the main window, flyout, tray icon, tooltip and taskbar
   overlay.

## 6. Windows 11 UX

### Tray

- Gauge icon in green/amber/red/grey with the same thresholds as macOS, loaded at
  the DPI-correct small-icon size.
- Left click opens the flyout (total, status summary, rows with show/hide ticks,
  bars, actions). Rev. 2 anchors it to the icon rectangle rather than the cursor.
- Right click opens the menu: Open, Refresh now, Start with Windows, Quit.
- Double click opens the main window.
- The first close-to-tray is explained once with a notification.
- **New (optional):** a notification when a visible provider crosses into
  red (limit reached, depleted wallet, or ≥ 90% of a window), sent at most once
  per provider per reset window. Off by default.

### Taskbar

- `TaskbarItemInfo.Overlay` shows the status dot on the taskbar button.
- Jump-list tasks *Open dashboard*, *Refresh now* and *Quit* forward to the
  running agent through the named pipe.
- **New setting "Keep on taskbar"** (off by default). When on, closing the window
  minimises it instead of hiding it, so the button, overlay and jump list stay
  visible all the time. That is the strongest taskbar presence Windows 11 allows a
  third-party app.
- Set an explicit AppUserModelID (`AICreditPulse.Agent`) on both the process and
  the Start-menu shortcut, so a pinned icon, the running window and the jump list
  are always grouped as one app.
- Windows 11 has no supported API for third-party taskbar widgets; none is used.

### Windows conventions

| macOS behaviour | Windows equivalent |
|---|---|
| `LSUIElement` (no Dock icon) | window hides to tray (or minimises with *Keep on taskbar*) |
| menu bar popover | tray flyout |
| window close leaves agent | Close hides; Quit exits |
| `SMAppService` launch at login | `HKCU\…\Run` + `--autostart`, honouring `StartupApproved` |
| single instance + reopen | `Local\` mutex + named pipe; a plain second launch opens the window |
| Retina | `PerMonitorV2` manifest |
| light/dark appearance | live `AppsUseLightTheme` + high-contrast fallback |
| 0600 key file | profile ACL + explicit current-user DACL |

## 7. Credentials and data

One folder name everywhere, **`AI CreditPulse`**, matching macOS
(`~/Library/Application Support/AI CreditPulse`):

```
%LOCALAPPDATA%\Programs\AI CreditPulse\     program files
%LOCALAPPDATA%\AI CreditPulse\.env          keys
%LOCALAPPDATA%\AI CreditPulse\custom_providers.json
%LOCALAPPDATA%\AI CreditPulse\settings.json
```

The baseline has not shipped, so no migration from `AI Credit Pulse` is needed.
If a preview build was installed, the app moves the old folder on first start.

The `.env` rules are a direct port: `KEY=VALUE`, comments preserved,
single-line sanitisation, the no-clobber rule for empty writes, atomic replace and
hot reload. The file is plaintext by design (hand-editable, like macOS),
protected by the profile ACL plus an explicit current-user DACL. If a deployment
needs encryption at rest, the next step is DPAPI with a reveal/copy flow; that
gives up hand-editing, so it should be an opt-in setting rather than the default.

Credential ladders preserved; Windows differences:

- Claude: `CLAUDE_CONFIG_DIR` (new) → `%USERPROFILE%\.claude\.credentials.json` →
  read-only Credential Manager (`CredRead`, `Claude Code-credentials`) →
  `CLAUDE_CODE_OAUTH_TOKEN`.
- Codex: `CODEX_HOME` (new) → `%USERPROFILE%\.codex\auth.json`.
- OpenCode: read-only SQLite `credential` table, then v1 `auth.json`, under
  `%USERPROFILE%\.local\share\opencode`, `%APPDATA%\opencode` and
  `%LOCALAPPDATA%\opencode`.
- Hermes/Nous: `HERMES_HOME`, `HERMES_PROFILE_HOME`, `%USERPROFILE%\.hermes`.
- No provider CLI store is ever written.

## 8. Installer, uninstaller and signing

NSIS 3, per-user, one Setup `.exe`, **no UAC**:

- The install directory is forced to end in `\AI CreditPulse`
  (`.onVerifyInstDir`).
- Components: the app (required), Start-menu shortcut, optional desktop shortcut,
  and optional "Start with Windows". Shortcuts carry the explicit AppUserModelID.
- Upgrade: `--quit` the running agent gracefully, wait up to 3 s, then
  `taskkill` as a fallback; replace files; refresh the uninstall entry.
- Registers `HKCU\…\Uninstall\AICreditPulse` (DisplayName, DisplayVersion,
  Publisher, DisplayIcon, InstallLocation, UninstallString, QuietUninstallString,
  EstimatedSize, NoModify, NoRepair), so the app appears in Settings → Apps →
  Installed apps.
- Uninstall: graceful quit; remove shortcuts, the Run and StartupApproved values,
  the registry keys and **only the installed files**; then a non-recursive
  `RMDir`. It asks before deleting `%LOCALAPPDATA%\AI CreditPulse` (default "No").
  A silent `/S` uninstall always keeps user data.
- Payload: a self-contained, ReadyToRun **folder** publish, not single-file.

### Signing and SmartScreen (corrected)

- **Signing is required before anyone else installs the app.** Unsigned
  executables are blocked outright on PCs with Smart App Control enabled, and
  on other PCs they show the "Windows protected your PC" warning.
- **No certificate type removes the first-download warning any more.** OV and EV
  certificates both build reputation over time. EV has not been a shortcut since
  2024, so its premium is not justified here.
- **Recommended: Microsoft Artifact Signing** (formerly Trusted Signing), from
  $9.99/month. It needs no hardware token, integrates with GitHub Actions, and
  Microsoft validates the publisher identity first. Fallback: an OV certificate
  from a public CA ($150–300/year).
- Sign `AICreditPulse.exe`, the uninstaller (using `!uninstfinalize`) and the
  Setup EXE with RFC 3161 timestamps. Use the **same identity for every release**
  so publisher reputation carries over.
- Publish SHA-256 checksums with each release.

MSIX/Store remains out of scope for the first release. It is, however, the only
route with no SmartScreen prompt at all, so reconsider it if first-run friction
stops users installing.

## 9. Security posture

- Credential reads are read-only. The app writes only `.env`,
  `custom_providers.json`, `settings.json` and `error.log`.
- Network traffic goes only to each provider's HTTPS API. There is no telemetry,
  relay or update client.
- The safe-vocabulary sanitiser is shared with macOS, so provider payload text
  never reaches the UI.
- **To implement:** the custom-provider editor warns that the key is sent to the
  entered host, and requires a confirmation for `http://` (non-TLS) URLs.
- All dependencies are audited: `NuGetAuditMode=all` and warnings-as-errors for
  NU1901–NU1904 in CI, so transitive CVEs fail the build.
- The installer and app run `asInvoker`; the app manifest is PerMonitorV2 and
  long-path aware; the pipe server accepts only the current user.

## 10. Build, test, release

```
scripts/build.sh        # Linux/CI: smoke → publish win-x64 → NSIS → SHA256
scripts/build.ps1       # Windows host equivalent (+ signing when secrets exist)
```

Verified status:

| Check | Rev. 1 (.NET 8) | R1 (.NET 10, current) |
|---|---|---|
| Build | 0 warn / 0 err *(transitive audit off)* | 0 warn / 0 err, transitive audit on, vulnerabilities = errors |
| Core smoke | 51/51 | **71/71** (adds change events, cache rules, OpenRouter/DeepSeek/Z.ai fixtures, migration) |
| Publish | 70 MB single-file EXE | ReadyToRun folder, 258 files, 159 MB |
| Installer | 64 MB | **48 MB**, contains app folder + manifest + Uninstall.exe |
| Installer behaviour on Windows | untested | **12/12 on `windows-latest`** (CI run 47285651231): subfolder guard, uninstall entry, agent starts, upgrade stops it, uninstall removes only installed files, user's file survives |
| Core smoke on Windows | — | **70/70** on `windows-latest` (the Unix file-mode check is Linux-only) |
| UI self-test (`--selftest`) | — | added in R3; runs in CI after the build |
| Ran on a Windows 11 desktop (human) | **no** | **no** |

**New UI smoke (Windows CI only).** A `--selftest` switch starts the app,
creates the tray icon, opens and closes the window and flyout, writes a result
file and exits. Add FlaUI checks for the main window's controls. This runs in
`windows-latest` CI and catches XAML binding or startup crashes that Linux cannot.
It does not replace a human pass on a real desktop.

CI on `windows-latest` (workflow present): restore, build, Core smoke, UI smoke,
publish, NSIS, sign, and upload to a GitHub Release on tag. `windows/dist/` is not
committed.

## 11. Delivery plan (revised)

| Phase | Work | Estimate |
|---|---|---|
| 0–3 | Stack, Core port, WPF shell, installer baseline | done |
| **R1** | **Fixes:** .NET 10 retarget, SQLite pin, OpenRouter bug + fixture, installer dir guard/scoped delete/graceful quit, folder publish, single data-folder name, refresh/probe cache rules, gitignore + CHANGELOG status (+ `CODEX_HOME`/`CLAUDE_CONFIG_DIR` from R2, + installer smoke from R3) | **done** |
| R2 | UX additions: Keep on taskbar (default off), taskbar-edge flyout placement, DPI tray icon, live theme + high contrast, automation names, custom-URL warning | **done**. Explicit AppUserModelID dropped (see below); red-threshold notifications added in rev. 2.3, off by default |
| R3 | UI self-test (`--selftest`) + installer smoke in Windows CI | **done**. FlaUI not added (see below) |
| 4 | Windows 11 QA on a real desktop against §13 | 2–3 days |
| 5 | Artifact Signing, Release workflow, checksums, release notes | 1 day (+ identity validation lead time) |
| opt. | Red-threshold notifications; ARM64 leg; winget manifest | 0.5 day each |
| **Remaining to signed public release** | | **≈ 3–5 working days** (QA fixes + signing), plus identity-validation lead time |

**Why no explicit AppUserModelID.** Setting one on the process without also
stamping it on the Start-menu shortcut makes Windows treat a pinned shortcut
and the running window as two different apps, which is the grouping problem it
was meant to prevent. NSIS can only stamp it with a third-party plugin. Without
an explicit ID, Windows derives one from the EXE path for both the shortcut and
the window, so they already group correctly.

**Why no FlaUI.** The UI self-test drives the real views inside the app and fails
on any WPF binding error, which is the class of bug Linux builds cannot catch.
FlaUI would mainly add UI-tree checks through UI Automation; the screen-reader
names are set in XAML and are best confirmed by the human QA pass with
Narrator.

## 12. Risks and mitigations

| Risk | Impact | Mitigation |
|---|---|---|
| WPF shell not yet run on Windows | Runtime binding/layout bugs | R3 UI smoke in CI, then the phase-4 desktop pass |
| Flyout positioned at cursor | Can sit off the taskbar edge, or on the wrong monitor after a display change | R2: anchor to the icon rectangle (`Shell_NotifyIconGetRect`); WPF clamps to the work area |
| Claude Code's Windows credential shape differs | Claude row reads no token | File first; `CredRead` best-effort; paste `CLAUDE_CODE_OAUTH_TOKEN` |
| OpenCode SQLite schema changes | Local login missed | Wrapped read-only query; `auth.json` and `.env` fall back |
| Bundled native SQLite CVEs | Known-vulnerable binary shipped | Pin the patched provider; CI fails on audit warnings; alternatively use Windows' own `winsqlite3.dll`, which Windows Update services |
| Smart App Control blocks unsigned app | App won't start on some PCs | Sign every release (phase 5) |
| Runtime EOL drift | Repeat of the .NET 8 situation | LTS-only policy; a retarget is scheduled per LTS |
| Billable Z.ai probe repeated | Small per-call cost | Probe TTL survives forced refreshes (R1) |
| Uninstall deletes user folder | Data loss | Directory guard + scoped deletion (R1) |

## 13. Acceptance criteria

- Windows 11 x64: per-user install with no UAC; the install path ends in
  `\AI CreditPulse`; the uninstall entry appears in Settings → Apps.
- Installs and runs on a clean VM with **Smart App Control on** (signed build).
- The tray icon is sharp at 100%, 150% and 200%, shows green/amber/red/grey, and
  updates after refresh and visibility changes.
- The flyout opens next to the icon on a bottom taskbar and on a secondary
  monitor; double click opens the window; the right-click menu works.
- Closing the window keeps the agent running. With *Keep on taskbar*, the button,
  overlay and jump list stay visible.
- All nine rows render; OpenRouter shows a wallet amount for a valid key;
  unconfigured rows are grey; failures are red and bounded to their row.
- `.env` save, hot reload, no-clobber and custom-provider CRUD all work. Saving a
  key does not re-run the Z.ai probe inside its 15-minute TTL.
- Start with Windows survives sign-out, and a toggle in either the app or Windows
  Settings is reflected in the other.
- A second launch forwards to the one running instance; pinned jump-list tasks
  work.
- Upgrade over a running agent leaves no ghost tray icon.
- Uninstall removes only the installed files, shortcuts and registry entries, and
  the data prompt behaves as described; `/S` install and uninstall both succeed.
- Light/dark switching while running and high-contrast mode render correctly;
  Narrator announces each checkbox and gear button with its provider name.

## 14. Implemented baseline

```
docs/WINDOWS-PORT-PROPOSAL.md                this document (rev. 2.1)
windows/README.md                            build/install notes
windows/AI-CreditPulse.sln
windows/src/AICreditPulse.Core/              Core port (9 adapters + custom)
windows/src/AICreditPulse.App/               WPF tray agent
windows/tests/AICreditPulse.Core.Smoke/      71-check headless suite
windows/installer/AI-CreditPulse.nsi         manifest-based, directory-guarded
windows/scripts/build.sh | build.ps1         build + install manifest
windows/scripts/installer-smoke.ps1          CI install/upgrade/uninstall checks
windows/scripts/gen_icons.py
windows/global.json, Directory.Build.props   SDK pin, NuGet audit as errors
.github/workflows/windows.yml                windows-latest build + installer smoke
windows/dist/                                build output, not tracked by git
```

The R1 build (installer `AI-CreditPulse-Setup-0.2.0.exe`, 48 MB) replaces the
rev. 1 binaries. It is still an unsigned preview that has not run on a Windows
desktop, so do not hand it to anyone yet.

## 15. Next steps

**First, the Windows desktop QA pass (yours).** CI now proves the app starts on
Windows, renders without binding errors and installs, upgrades and uninstalls
safely. It cannot judge what a person sees: tray click behaviour, flyout
position on your taskbar and monitors, sharpness at 100/150/200% scaling, dark
mode and high contrast, Narrator, jump-list tasks when pinned, Start with
Windows across a sign-out, and Keep on taskbar. Download the
`AI-CreditPulse-Windows` artifact from the latest green run of the *Windows
build* workflow, install it on a Windows 11 x64 machine (ideally a clean VM with
Smart App Control **off**, because the build is unsigned), work through §13 and
send me anything that fails. I will fix it.

**In parallel, signing (yours to start).** It needs a verified publisher
identity that only you can supply, and validation can take days. Create a
Microsoft Artifact Signing account (or buy an OV certificate), complete identity
validation and add the credentials as GitHub Actions secrets; I will then add the
signing step for the app, uninstaller and Setup EXE. After that, repeat the
install on a VM with Smart App Control **on**.

**macOS check (yours, short).** The *macOS build* workflow now builds, smoke
tests, packages and launch-checks the app on a GitHub Mac runner. What it cannot
see is the menu bar: download the `AI-CreditPulse-macOS` artifact, confirm the
gauge appears and the dropdown opens, and report anything odd.

ARM64, winget and MSIX/Store remain optional, at about half a day each once you
want them. I recommend winget first.
