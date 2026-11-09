# Changelog

All notable changes to **AI CreditPulse** are documented here.
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versioning is [SemVer](https://semver.org/) (pre-1.0, so 0.x is allowed to
break).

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
