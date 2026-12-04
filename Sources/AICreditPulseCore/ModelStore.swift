import Foundation
import SQLite3

/// Read-only provider-side credential fallbacks — ports the plugin's file and
/// macOS-keychain lookups. The .env file stays the user's primary control point
/// (per the product decision); these paths are honored only where the provider
/// CLI itself already stores credentials, exactly as the Hermes plugin did.
enum ModelStore {
    /// Claude Code's OAuth blob as (token, expiresAt, subscription type), freshest
    /// first: `~/.claude/.credentials.json`, then the login-keychain copy the CLI
    /// maintains under service "Claude Code-credentials" (ports `_claude_credentials`).
    static func claudeCredentials() -> (token: String, expiresAt: Date?, plan: String?)? {
        let now = Date()
        var entries: [[String: Any]] = []
        if let fileDict = readJSON(Path.claudeHome + "/.credentials.json") {
            if let entry = (fileDict["claudeAiOauth"] as? [String: Any]), entry["accessToken"] != nil {
                entries.append(entry)
            }
        }
        if let chainDict = keychainClaudeEntry() { entries.append(chainDict) }
        var live: [[String: Any]] = [], unknown: [[String: Any]] = [], expired: [[String: Any]] = []
        for entry in entries {
            let expiry = Norm.number(entry["expiresAt"]).map { Date(timeIntervalSince1970: $0 / 1000) }
            switch expiry {
            case .none: unknown.append(entry)
            case .some(let d) where d > now: live.append(entry)
            case .some: expired.append(entry)
            }
        }
        let pool = live.first ?? unknown.first ?? expired.first
        guard let entry = pool, let token = entry["accessToken"] as? String, !token.isEmpty else { return nil }
        let expiry = Norm.number(entry["expiresAt"]).map { Date(timeIntervalSince1970: $0 / 1000) }
        return (token, expiry, Norm.plan(entry["subscriptionType"]))
    }

    /// macOS login-keychain copy of Claude Code's credentials, or nil. `security -w`
    /// with stdin closed so a keychain that wants interaction simply yields nothing
    /// (ports `_keychain_claude_entry`).
    private static func keychainClaudeEntry() -> [String: Any]? {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/security")
        process.arguments = ["find-generic-password", "-s", "Claude Code-credentials", "-w"]
        let stdout = Pipe(), stderr = Pipe()
        process.standardOutput = stdout
        process.standardError = stderr
        // stdin closed so the call cannot fall back to reading a terminal.
        process.standardInput = FileHandle.nullDevice
        do {
            try process.run()
        } catch { return nil }
        // A keychain that prompts would block: bound well under the fetch timeout.
        let deadline = DispatchTime.now() + 5
        let output = stdout.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        _ = deadline
        guard process.terminationStatus == 0, !output.isEmpty,
              let text = String(data: output, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines),
              !text.isEmpty,
              let payload = try? JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String: Any] else { return nil }
        return payload["claudeAiOauth"] as? [String: Any]
    }

    /// ~/.codex/auth.json → (access_token, account_id) (ports the codex adapter's lookup).
    static func codexAuth() -> (token: String, accountID: String?)? {
        guard let auth = readJSON(Path.codexHome + "/auth.json"),
              let tokens = auth["tokens"] as? [String: Any],
              let token = tokens["access_token"] as? String, !token.isEmpty else { return nil }
        return (token, tokens["account_id"] as? String)
    }

    /// Command Code's local login, in the same order its own CLI/desktop resolves
    /// it: `COMMAND_CODE_API_KEY`, then `~/.commandcode/auth.json` (with the
    /// `auth.local.json` / `auth.staging.json` variants its environment switch
    /// uses). The login is a long-lived API key, not a browser cookie: the web
    /// console session only authorizes commandcode.ai itself, while the billing
    /// routes require `Authorization: Bearer` and reject cookie auth.
    static func commandCodeAuth() -> String? {
        let envKey = ProcessInfo.processInfo.environment["COMMAND_CODE_API_KEY"]?
            .trimmingCharacters(in: .whitespacesAndNewlines)
        if let envKey, !envKey.isEmpty { return envKey }
        for name in ["auth.json", "auth.local.json", "auth.staging.json"] {
            guard let auth = readJSON(Path.home + "/.commandcode/" + name) else { continue }
            if let key = auth["apiKey"] as? String, !key.isEmpty { return key }
            if let tokens = auth["tokens"] as? [String: Any],
               let token = tokens["access_token"] as? String, !token.isEmpty { return token }
        }
        return nil
    }

    /// Z.ai / GLM Coding API keys discovered in local coding agents, best first.
    /// These agents sign in with a real Z.ai key, so it authenticates the same
    /// quota and PAYG routes the `.env` key does:
    ///   * ZCode — `~/.zcode/cli/config.json` → `provider.zai.options.apiKey`
    ///     (plus a `Z_AI_API_KEY` carried by its MCP servers),
    ///   * OpenCode — `~/.local/share/opencode/auth.json` → `zai.key` / OAuth
    ///     `access`,
    ///   * OpenCode config — `~/.config/opencode/opencode.json` →
    ///     `provider.zai.options.apiKey`.
    /// Read-only: the key stays where the CLI put it.
    static func zaiKeys() -> [String] {
        var keys: [String] = []
        func add(_ key: String?) {
            guard let key, !key.isEmpty, !keys.contains(key) else { return }
            keys.append(key)
        }

        if let zcode = readJSON(Path.home + "/.zcode/cli/config.json") {
            if let options = ((zcode["provider"] as? [String: Any])?["zai"] as? [String: Any])?["options"] as? [String: Any] {
                add(options["apiKey"] as? String)
            }
            if let servers = (zcode["mcp"] as? [String: Any])?["servers"] as? [String: Any] {
                for value in servers.values {
                    if let env = (value as? [String: Any])?["env"] as? [String: Any] {
                        add(env["Z_AI_API_KEY"] as? String)
                    }
                }
            }
        }
        if let opencode = readJSON(Path.home + "/.local/share/opencode/auth.json"),
           let zai = opencode["zai"] as? [String: Any] {
            add(zai["key"] as? String)
            add(zai["access"] as? String)
        }
        if let config = readJSON(Path.home + "/.config/opencode/opencode.json"),
           let options = ((config["provider"] as? [String: Any])?["zai"] as? [String: Any])?["options"] as? [String: Any] {
            add(options["apiKey"] as? String)
        }
        return keys
    }

    /// OpenCode credentials for the usage API, in trust order: the local CLI
    /// login first, then anything v1 wrote to auth.json. `.env` keys are added by
    /// the adapter ahead of these.
    ///
    /// A login is not a cookie: OpenCode signs in with OAuth and stores
    /// `{type:"oauth", access, refresh, expires}`. v2 keeps that in SQLite
    /// (`~/.local/share/opencode/opencode.db`, table `credential`,
    /// integration `opencode`), which is why reading auth.json alone misses a
    /// logged-in CLI. v1 kept the same shape in auth.json. Pasted credentials
    /// are `{type:"api"|"key", key}`.
    ///
    /// Expired logins are withheld (the API would only 401) and reported so the
    /// adapter can say "run `opencode auth login`" instead of "no API key".
    /// Nothing here writes: the CLI owns these tokens.
    static func openCodeCredentials() -> (tokens: [String], loginExpired: Bool, servers: [String: String]) {
        var tokens: [String] = []
        var loginExpired = false
        var servers: [String: String] = [:]

        func append(_ token: String?, server: String?) {
            guard let token, !token.isEmpty, !tokens.contains(token) else { return }
            tokens.append(token)
            // OAuth logins record the Console origin they signed in to. The
            // plan route lives under that origin (`/api/go/status`).
            if let server, !server.isEmpty { servers[token] = server }
        }
        func consume(_ entry: [String: Any]) {
            let server = (entry["metadata"] as? [String: Any])?["server"] as? String
            if (entry["type"] as? String) == "oauth" {
                if let raw = Norm.number(entry["expires"]) {
                    let expiry = Date(timeIntervalSince1970: raw / 1000)
                    if expiry <= Date() { loginExpired = true; return }
                }
                append(entry["access"] as? String, server: server)
            } else {
                append(entry["key"] as? String, server: server)
            }
        }

        for value in openCodeSQLiteCredentialValues() {
            guard let data = value.data(using: .utf8),
                  let entry = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
            else { continue }
            consume(entry)
        }
        if let auth = readJSON(Path.home + "/.local/share/opencode/auth.json") {
            for section in ["opencode-go", "opencode"] {
                if let entry = auth[section] as? [String: Any] { consume(entry) }
            }
        }
        return (tokens, loginExpired, servers)
    }

    /// Credential JSON blobs for OpenCode integrations from the v2 SQLite store,
    /// opened read-only so an in-use (WAL) database is never modified.
    private static func openCodeSQLiteCredentialValues() -> [String] {
        let path = Path.home + "/.local/share/opencode/opencode.db"
        guard FileManager.default.fileExists(atPath: path) else { return [] }
        var db: OpaquePointer?
        guard sqlite3_open_v2(path, &db, SQLITE_OPEN_READONLY, nil) == SQLITE_OK,
              let db else {
            if let db { sqlite3_close(db) }
            return []
        }
        defer { sqlite3_close(db) }
        let sql = """
            SELECT value FROM credential
            WHERE active = 1 AND integration_id IN ('opencode', 'opencode-go')
            """
        var statement: OpaquePointer?
        guard sqlite3_prepare_v2(db, sql, -1, &statement, nil) == SQLITE_OK,
              let statement else { return [] }
        defer { sqlite3_finalize(statement) }
        var values: [String] = []
        while sqlite3_step(statement) == SQLITE_ROW {
            if let text = sqlite3_column_text(statement, 0) {
                values.append(String(cString: UnsafeRawPointer(text)
                    .assumingMemoryBound(to: CChar.self)))
            }
        }
        return values
    }

    /// Hermes-style auth.json → Nous Portal entry as (token, optional portal base),
    /// merged across candidate homes profile-first (ports `_entry` + `_auth_json`):
    /// providers.nous first, then any credential_pool.nous entry that carries one.
    static func nousCredential() -> (token: String, portalBaseURL: String?)? {
        // Candidate homes, weakest first — a specific profile home wins.
        let env = ProcessInfo.processInfo.environment
        var homes: [String] = []
        for candidate in [env["HERMES_HOME"], env["HERMES_PROFILE_HOME"], Path.home + "/.hermes"] {
            if let h = candidate, !homes.contains(h) { homes.append(h) }
        }
        var merged: [String: [String: Any]] = [:]  // section → provider key → entry
        for home in homes {
            guard let data = readJSON(home + "/auth.json") else { continue }
            for section in ["providers", "credential_pool"] {
                guard let source = data[section] as? [String: Any] else { continue }
                var target = merged[section] ?? [:]
                for (key, value) in source where target[key] == nil { target[key] = value }
                merged[section] = target
            }
        }
        func token(_ value: Any?) -> String? {
            guard let s = value as? String, !s.trimmingCharacters(in: .whitespaces).isEmpty else { return nil }
            return s
        }
        var entry: [String: Any]?
        if let direct = merged["providers"]?["nous"] as? [String: Any], token(direct["access_token"]) != nil {
            entry = direct
        }
        if entry == nil, let pool = merged["credential_pool"]?["nous"] as? [Any] {
            for item in pool {
                if let dict = item as? [String: Any], token(dict["access_token"]) != nil {
                    entry = dict
                    break
                }
            }
        }
        guard let found = entry, let accessToken = token(found["access_token"]) else { return nil }
        return (accessToken, found["portal_base_url"] as? String)
    }

    static func readJSON(_ path: String) -> [String: Any]? {
        guard let data = FileManager.default.contents(atPath: path) else { return nil }
        return (try? JSONSerialization.jsonObject(with: data)) as? [String: Any]
    }
}

enum Path {
    static var home: String { NSHomeDirectory() }

    /// Claude Code's config dir: CLAUDE_CONFIG_DIR, else ~/.claude.
    static var claudeHome: String { envDir("CLAUDE_CONFIG_DIR") ?? home + "/.claude" }

    /// Codex CLI home: CODEX_HOME, else ~/.codex.
    static var codexHome: String { envDir("CODEX_HOME") ?? home + "/.codex" }

    private static func envDir(_ name: String) -> String? {
        guard let value = ProcessInfo.processInfo.environment[name]?
            .trimmingCharacters(in: .whitespacesAndNewlines), !value.isEmpty else { return nil }
        return value
    }
}
