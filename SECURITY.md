# Security

AI CreditPulse handles provider credentials, so its security model is
deliberately small: **one local key file, read-only reuse of local CLI logins,
and direct HTTPS to each provider**. There is no account system, no middle
server, and no telemetry.

## Credential sources

| Source | Where it comes from | Does the app write it? |
|---|---|---|
| App key file (macOS) | `~/Library/Application Support/AI CreditPulse/.env` (mode `600`) | **Yes** — the only credential file it writes |
| App key file (Windows) | `%LOCALAPPDATA%\AI CreditPulse\.env` (current-user DACL) | **Yes** — the only credential file it writes |
| Custom providers | `custom_providers.json` next to the app `.env` (mode `600` / user DACL) | **Yes** |
| Claude Code (macOS) | login keychain (`/usr/bin/security find-generic-password`), `~/.claude` (or `CLAUDE_CONFIG_DIR`) files | No |
| Claude Code (Windows) | Windows Credential Manager generic credential `Claude Code-credentials` (`CredRead`, read-only), `%USERPROFILE%\.claude\.credentials.json` | No |
| Codex | `auth.json` under `CODEX_HOME`, else `~/.codex` / `%USERPROFILE%\.codex` | No |
| OpenCode | `~/.local/share/opencode/opencode.db` (SQLite, opened **read-only**) and v1 `auth.json` | No |
| CommandCode | `~/.commandcode/auth.json` (and `auth.local.json` / `auth.staging.json`) | No |
| Z.ai / GLM | `~/.zcode/cli/config.json`, `~/.config/opencode/opencode.json`, OpenCode `auth.json` | No |
| Nous Portal | Hermes `auth.json` (`~/.hermes` profile; `HERMES_HOME` / `HERMES_PROFILE_HOME` honoured) | No |

The local-login readers are **read-only** and only touch the paths above. They
never rewrite, migrate, or delete a CLI's credentials. Expired OpenCode logins
are withheld and reported with the command to fix them
(`opencode auth login`).

## Storage rules

- The macOS app's `.env` is created `0600` and re-checked on every write.
- The Windows build writes `%LOCALAPPDATA%\AI CreditPulse\.env` atomically
  (temp file + move), inherits the per-user profile ACL, and additionally applies
  a best-effort current-user-only DACL. It is plaintext by design so the file can
  be inspected and hand-edited; on a shared PC use BitLocker/EFS and separate
  Windows accounts. DPAPI encryption is the next step if plaintext is not
  acceptable for a deployment.
- Values are sanitized to a single line before writing (a pasted multi-line
  value can never split the file).
- The macOS smoke test runs against a sandboxed temporary `.env` and checksums the
  real key file before/after; a test run that touches it fails. The Windows Core
  suite uses the same override mechanism and never reads the real file.
- Keys are held in memory only while a provider request is in flight.

## Network

The app talks only to the providers' own HTTPS APIs, with the user's
credentials. It does **not** send keys, usage data, or diagnostics anywhere
else. Endpoints include:

`api.anthropic.com`, ChatGPT/Codex backend, `openrouter.ai`,
`api.deepseek.com`, `api.z.ai`, `opencode.ai`, `api.commandcode.ai`,
`inference-api.nousresearch.com`, and the ILMU console.

No analytics, crash reporting, update pings, or telemetry SDKs are bundled.
The Windows build includes two local libraries: Hardcodet.NotifyIcon.Wpf (the
tray icon control) and Microsoft.Data.Sqlite (read-only OpenCode credential
lookup, with the native SQLite pinned to a patched build). Neither performs
network I/O. Windows builds audit all direct and transitive NuGet packages and
fail on any known vulnerability.

## Process execution

- On macOS the only process the app launches for credentials is
  `/usr/bin/security find-generic-password` (Claude keychain read). It passes
  fixed arguments and no user-controlled shell string.
- On Windows Claude credentials are read through `CredRead` in-process; there is
  no shell invocation. The installer/uninstaller first asks the running agent to
  `--quit`, and uses `taskkill` (current user's process only) as a fallback.
  Uninstall deletes only the files listed in the build-generated install
  manifest; it never removes a folder recursively except the app's own data
  folder, and only after the user confirms.
- Error text shown in the UI goes through a safe-vocabulary sanitizer; raw HTTP
  bodies and tokens are not logged or displayed.
- The Windows build has no telemetry or update client. It talks only to the
  provider HTTPS APIs listed above.

## Trust boundary

Local CLI credentials are only as protected as the user's own account. Any
process running as that user can read the same files. This is by design — the
app reuses a login you already made rather than asking you to copy secrets into
another store. Use FileVault (macOS) or BitLocker (Windows) and normal account
hygiene. Windows administrators and SYSTEM can read a user profile; the DACL is
not a defence against a compromised machine.

## Security review — 2026-11-09

Checked with **Mimosa 1.0.4** (ZCode's local-first security plugin), plus a
manual review of credential handling:

- `mimosa audit .` — 0 high / 0 medium / 0 low findings; 0 dependency
  vulnerabilities. (The bundled native ruleset has no Swift coverage, so this
  is supporting evidence, not a full Swift audit.)
- `mimosa security-scan run .` — sealed scan
  `scan-2026-11-09T02-44-33.329Z-632eb5217735`: **0 findings**, coverage
  `complete`, seal
  `sha256:98557cbc65826f74c4a310b6b2273ae90455968d13fefcd247c4e58cfc04566b`.
- `pii-check`, `agent-check`, `release-check`, `supply-chain-check`, and
  `delivery-check` — all clear.
- `git-secrets` — 2 high-severity matches, both **false positives**: the
  smoke-test fixtures `sk-test-1234`, `sk-rotated-5678`, and
  `nous-test-token` in `Sources/AICreditPulseSmoke/main.swift` (from commit
  `511920a`). They are deliberately fake values used only inside the
  sandboxed test `.env`; no live API ever sees them. A full-history scan
  found no real provider key, private key, or token.

Rewriting history is **not** warranted for fake test values. If scanner noise
becomes a problem, the fixtures can be renamed to non-secret-looking strings in
a future commit.

## Reporting

Open a private security advisory on the GitHub repository (or contact the
maintainer directly) rather than filing a public issue for a credential leak or
auth bypass. Include the affected version, macOS version, and reproduction
steps. Do not include real keys in the report.
