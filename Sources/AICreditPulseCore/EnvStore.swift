import Foundation
import Dispatch

/// Reads API keys from the app's local `.env` (KEY=VALUE). Ports the plugin's
/// `_load_env` / `_refresh_env`: the file is re-read whenever its mtime changes,
/// so a rotated key becomes visible without restarting the app.
///
/// Location: ~/Library/Application Support/AI CreditPulse/.env
/// The Settings UI writes this file; hand-editing works too.
public final class EnvStore: @unchecked Sendable {
    public static let shared = EnvStore()

    public static var defaultURL: URL { overrideURL ?? standardURL }

    private static let standardURL = FileManager.default
        .urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        .appendingPathComponent("AI CreditPulse", isDirectory: true)
        .appendingPathComponent(".env")

    /// Test-only override: when set (smoke), every operation targets that URL
    /// instead of the user's real key file — headless tests must never be able
    /// to destroy stored keys.
    nonisolated(unsafe) public static var overrideURL: URL?

    private var values: [String: String] = [:]
    private var watchedPath: String?
    private var watcher: DispatchSourceFileSystemObject?
    private let lock = NSLock()

    private init() {
        _ = load()
        watch()
    }

    private func load() -> [String: String] {
        let path = Self.defaultURL.path
        var pairs: [String: String] = [:]
        guard let text = try? String(contentsOf: Self.defaultURL, encoding: .utf8) else {
            return pairs
        }
        _ = path
        for rawLine in text.split(separator: "\n", omittingEmptySubsequences: false) {
            let line = rawLine.trimmingCharacters(in: .whitespaces)
            guard !line.isEmpty, !line.hasPrefix("#"), line.contains("=") else { continue }
            let parts = line.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false)
            guard parts.count == 2 else { continue }
            // A continuation of a value that wrapped past its line parses as a
            // "name" that starts with a quote — never a key.
            let key = String(parts[0]).trimmingCharacters(in: .whitespaces)
            if key.hasPrefix("\"") || key.hasPrefix("'") { continue }
            var value = String(parts[1]).trimmingCharacters(in: .whitespaces)
            // Port of the Python reader's quote stripping.
            if value.count >= 2 {
                for quote in ["\"", "'"] where value.hasPrefix(quote) && value.hasSuffix(quote) {
                    value = String(value.dropFirst().dropLast())
                }
            }
            pairs[key] = value
        }
        watchedPath = Self.defaultURL.path
        return pairs
    }

    /// Key by one or more names, first non-empty wins (ports `_key`). Reads the
    /// .env each call through the mtime-guarded refresh; process env follows.
    public func key(_ names: String...) -> String? {
        key(Array(names))
    }

    public func key(_ names: [String]) -> String? {
        refreshIfChanged()
        lock.lock(); defer { lock.unlock() }
        return keyNoLock(names)
    }

    /// Every configured value for these names (env first, then process
    /// environment), deduplicated. Port of the plugin's `_key_candidates`:
    /// one credential can be refused while another is entitled, so a list.
    public func keyCandidates(_ names: [String]) -> [String] {
        refreshIfChanged()
        lock.lock(); defer { lock.unlock() }
        var found: [String] = []
        for n in names {
            if let v = values[n], !v.isEmpty, !found.contains(v) { found.append(v) }
        }
        let process = ProcessInfo.processInfo.environment
        for n in names {
            if let v = process[n], !v.isEmpty, !found.contains(v) { found.append(v) }
        }
        return found
    }

    private func keyNoLock(_ names: [String]) -> String? {
        for n in names {
            if let v = values[n], !v.isEmpty { return v }
        }
        for n in names {
            if let v = ProcessInfo.processInfo.environment[n], !v.isEmpty { return v }
        }
        return nil
    }

    private func refreshIfChanged() {
        lock.lock()
        let path = Self.defaultURL
        let mtime = (try? path.resourceValues(forKeys: [.contentModificationDateKey]))?
            .contentModificationDate
        var changed: [String] = []
        if mtime != lastMtime {
            let loaded = load()
            changed = Self.changedNames(before: values, after: loaded)
            values = loaded
            lastMtime = mtime
        }
        lock.unlock()
        Self.postChange(changed)
    }

    /// Names whose effective value differs. Absent and empty are the same thing
    /// (an empty slot is unconfigured either way), so the launch skeleton of
    /// empty slots, or rewriting identical content, is not a change.
    public static func changedNames(before: [String: String], after: [String: String]) -> [String] {
        func effective(_ map: [String: String], _ name: String) -> String {
            (map[name] ?? "").trimmingCharacters(in: .whitespaces)
        }
        return Set(before.keys).union(after.keys)
            .filter { effective(before, $0) != effective(after, $0) }
            .sorted()
    }

    /// Posts `.envStoreDidChange` with `userInfo["names"]` — only when something
    /// really changed. Never called with the lock held.
    private static func postChange(_ names: [String]) {
        guard !names.isEmpty else { return }
        NotificationCenter.default.post(
            name: .envStoreDidChange, object: nil,
            userInfo: [EnvStore.changedNamesKey: names])
    }

    /// `userInfo` key of `.envStoreDidChange`: the `[String]` of changed names.
    public static let changedNamesKey = "names"

    private var lastMtime: Date?

    /// Writes `update` into .env, preserving comments and untouched keys.
    /// Values are quoted-safe: a value containing `"` is stored single-quoted.
    public func update(_ update: [String: String]) throws {
        let changed = try writeLocked(update)
        Self.postChange(changed)
    }

    private func writeLocked(_ update: [String: String]) throws -> [String] {
        lock.lock(); defer { lock.unlock() }
        let dir = Self.defaultURL.deletingLastPathComponent()
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        var lines: [String] = []
        if let text = try? String(contentsOf: Self.defaultURL, encoding: .utf8) {
            lines = text.split(separator: "\n", omittingEmptySubsequences: false).map(String.init)
        }
        var written = Set<String>()
        var result: [String] = []
        for rawLine in lines {
            let trimmed = rawLine.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("#") || trimmed.isEmpty {
                result.append(rawLine)
                continue
            }
            guard trimmed.contains("=") else {
                // Not a KEY=VALUE pair and not a comment: an orphan fragment
                // (e.g. a leftover quote from a value that once wrapped).
                continue
            }
            let name = trimmed.split(separator: "=", maxSplits: 1)[0]
                .trimmingCharacters(in: .whitespaces)
            if name.hasPrefix("\"") || name.hasPrefix("'") {
                // A continuation of a value that wrapped past its line: not a key.
                continue
            }
            if let v = update[name] {
                written.insert(name)
                let rawExisting = trimmed.split(separator: "=", maxSplits: 1,
                                                omittingEmptySubsequences: false)[1]
                    .trimmingCharacters(in: .whitespaces)
                // NO-CLOBBER: a launch-time skeleton update writes empty values
                // for every slot; an empty write must NEVER erase a credential
                // already in the file. (This bug silently wiped keys at every
                // app launch — `KEY=""` everywhere.)
                if v.trimmingCharacters(in: .whitespaces).isEmpty,
                   !Self.isEmptyStoredValue(rawExisting) {
                    result.append(rawLine)
                } else {
                    result.append("\(name)=\(quoted(v))")
                }
            } else {
                result.append(rawLine)
            }
        }
        // Append keys not present in the file yet.
        for (name, v) in update where !written.contains(name) {
            result.append("\(name)=\(quoted(v))")
        }
        var text = result.joined(separator: "\n")
        if !text.hasSuffix("\n") { text += "\n" }
        try text.write(to: Self.defaultURL, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: Self.defaultURL.path)
        let loaded = load()
        let changed = Self.changedNames(before: values, after: loaded)
        values = loaded
        lastMtime = (try? Self.defaultURL.resourceValues(forKeys: [.contentModificationDateKey]))?
            .contentModificationDate
        return changed
    }

    /// Removes one key line from .env (a deleted custom provider's credential).
    /// `update([key: ""])` cannot do this: the no-clobber rule ignores empty
    /// writes, so the deleted provider's key used to stay in the file.
    public func remove(_ name: String) throws {
        let changed: [String] = try {
            lock.lock(); defer { lock.unlock() }
            guard let text = try? String(contentsOf: Self.defaultURL, encoding: .utf8) else { return [] }
            let kept = text.split(separator: "\n", omittingEmptySubsequences: false).map(String.init)
                .filter { line in
                    let trimmed = line.trimmingCharacters(in: .whitespaces)
                    guard !trimmed.hasPrefix("#"), let eq = trimmed.firstIndex(of: "=") else { return true }
                    return trimmed[..<eq].trimmingCharacters(in: .whitespaces) != name
                }
            var out = kept.joined(separator: "\n")
            if !out.hasSuffix("\n") { out += "\n" }
            try out.write(to: Self.defaultURL, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: Self.defaultURL.path)
            let loaded = load()
            let diff = Self.changedNames(before: values, after: loaded)
            values = loaded
            lastMtime = (try? Self.defaultURL.resourceValues(forKeys: [.contentModificationDateKey]))?
                .contentModificationDate
            return diff
        }()
        Self.postChange(changed)
    }

    /// True when a stored raw value means "empty" — bare nothing or the two
    /// quoted-empts (`""` / `''`), which the reader strips back to empty.
    private static func isEmptyStoredValue(_ raw: String) -> Bool {
        var value = raw
        if value.count >= 2 {
            for quote in ["\"", "'"] where value.hasPrefix(quote) && value.hasSuffix(quote) {
                value = String(value.dropFirst().dropLast())
            }
        }
        return value.trimmingCharacters(in: .whitespaces).isEmpty
    }

    private func quoted(_ value: String) -> String {        // Credential pastes can come with trailing newlines (or a whole
        // multi-line clipboard): a newline inside a value breaks the one-line
        // KEY=VALUE format, splitting the file and orphaning quote fragments —
        // which then hid saved keys. Trim, and keep values single-line.
        let clean = value
            .replacingOccurrences(of: "\r", with: " ")
            .replacingOccurrences(of: "\n", with: " ")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        return clean.contains("\"") ? "'\(clean)'" : "\"\(clean)\""
    }

    // MARK: hot-reload watcher (ports the mtime polling half of `_refresh_env`)

    private func watch() {
        let path = Self.defaultURL.path
        guard !path.isEmpty else { return }
        let fd = open(path, O_EVTONLY)
        guard fd >= 0 else { return }  // file may not exist yet; refreshIfChanged covers it
        let source = DispatchSource.makeFileSystemObjectSource(
            fileDescriptor: fd, eventMask: [.write, .rename, .delete], queue: .main)
        source.setEventHandler { [weak self] in
            guard let self else { return }
            self.lock.lock()
            let loaded = self.load()
            // The app's own save already swapped these values in, so its echo
            // here diffs to nothing and posts nothing.
            let changed = Self.changedNames(before: self.values, after: loaded)
            self.values = loaded
            self.lastMtime = (try? Self.defaultURL.resourceValues(forKeys: [.contentModificationDateKey]))?
                .contentModificationDate
            self.lock.unlock()
            Self.postChange(changed)
            // Atomic writes (our `update`, TextEdit's save) REPLACE the file —
            // the old fd now points at a dead inode, so resubscribe to keep
            // watching further edits.
            if self.watchedPath == Self.defaultURL.path {
                self.watcher?.cancel()
                self.watcher = nil
                self.watch()
            }
        }
        source.setCancelHandler { close(fd) }
        source.resume()
        watcher = source
    }

    deinit { watcher?.cancel() }
}

extension Notification.Name {
    public static let envStoreDidChange = Notification.Name("EnvStoreDidChange")
}
