using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace AICreditPulse.Core.Storage;

/// <summary>
/// Reads/writes the app's local <c>.env</c> (KEY=VALUE). The file is re-read when
/// its mtime changes, so a rotated key becomes visible without a restart.
///
/// Windows location: %LOCALAPPDATA%\AI CreditPulse\.env (same folder name as
/// macOS' ~/Library/Application Support/AI CreditPulse)
/// (per-user profile ACLs, plus an explicit current-user-only DACL where possible).
/// </summary>
public sealed class EnvStore : IDisposable
{
    public static EnvStore Shared { get; } = new();

    /// <summary>Test-only override: every operation targets this file instead.</summary>
    public static string? OverridePath { get; set; }

    public static string DefaultPath => OverridePath ?? Path.Combine(DataDirectory, ".env");

    public static string DataDirectory => OverridePath is { } path
        ? Path.GetDirectoryName(path) ?? Path.GetTempPath()
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppFolderName);

    /// <summary>One product folder name on every platform.</summary>
    public const string AppFolderName = "AI CreditPulse";

    /// <summary>The folder name used by the rev. 1 preview builds.</summary>
    public const string LegacyFolderName = "AI Credit Pulse";

    /// <summary>
    /// Raised only when a key's effective value really changed (added, edited or
    /// removed). Rewriting identical content, the launch skeleton of empty slots,
    /// and the watcher echoing the app's own save all raise nothing.
    /// </summary>
    public event EventHandler<EnvChangedEventArgs>? Changed;

    private readonly object _gate = new();
    private Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private DateTime _lastMtime = DateTime.MinValue;
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;
    private bool _disposed;

    private EnvStore()
    {
        RefreshIfChanged();
        StartWatcher();
    }

    public string? Key(params string[] names) => Key((IEnumerable<string>)names);

    public string? Key(IEnumerable<string> names)
    {
        RefreshIfChanged();
        lock (_gate)
        {
            foreach (var name in names)
            {
                if (_values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
            foreach (var name in names)
            {
                var process = Environment.GetEnvironmentVariable(name);
                if (!string.IsNullOrWhiteSpace(process)) return process;
            }
        }
        return null;
    }

    /// <summary>Every configured value for these names, deduplicated: one credential
    /// can be refused while another is entitled, so a list.</summary>
    public IReadOnlyList<string> KeyCandidates(IEnumerable<string> names)
    {
        RefreshIfChanged();
        var nameList = names.ToList();
        lock (_gate)
        {
            var found = new List<string>();
            foreach (var name in nameList)
            {
                if (_values.TryGetValue(name, out var value) &&
                    !string.IsNullOrWhiteSpace(value) && !found.Contains(value))
                {
                    found.Add(value);
                }
            }
            foreach (var name in nameList)
            {
                var process = Environment.GetEnvironmentVariable(name);
                if (!string.IsNullOrWhiteSpace(process) && !found.Contains(process))
                {
                    found.Add(process);
                }
            }
            return found;
        }
    }

    public bool IsConfigured(string name) =>
        !string.IsNullOrWhiteSpace(Key(name));

    /// <summary>
    /// Writes <paramref name="update"/> into .env, preserving comments and untouched
    /// keys. Empty writes never erase an existing credential (no-clobber). Values
    /// are sanitized to a single line, exactly like the macOS build.
    /// </summary>
    public void Update(IReadOnlyDictionary<string, string> update)
    {
        IReadOnlyCollection<string> changed = [];
        lock (_gate)
        {
            var path = DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var lines = new List<string>();
            if (File.Exists(path))
            {
                lines.AddRange(File.ReadAllText(path, Encoding.UTF8)
                    .Split('\n')
                    .Select(line => line.TrimEnd('\r')));
            }

            var written = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    result.Add(rawLine);
                    continue;
                }
                var eq = trimmed.IndexOf('=');
                if (eq < 0) continue; // orphan fragment, not a comment
                var name = trimmed[..eq].Trim();
                if (name.StartsWith('"') || name.StartsWith('\'')) continue; // wrapped value continuation

                if (update.TryGetValue(name, out var value))
                {
                    written.Add(name);
                    var rawExisting = trimmed[(eq + 1)..].Trim();
                    if (string.IsNullOrWhiteSpace(value) && !IsEmptyStoredValue(rawExisting))
                    {
                        result.Add(rawLine); // no-clobber
                    }
                    else
                    {
                        result.Add($"{name}={Quoted(value)}");
                    }
                }
                else
                {
                    result.Add(rawLine);
                }
            }

            foreach (var (name, value) in update)
            {
                if (!written.Contains(name)) result.Add($"{name}={Quoted(value)}");
            }

            var text = string.Join('\n', result);
            if (!text.EndsWith('\n')) text += "\n";

            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            TryProtect(temp);
            File.Move(temp, path, overwrite: true);
            TryProtect(path);

            if (TryLoad(path, out var loaded))
            {
                changed = ReplaceValues(loaded, Mtime(path));
            }
        }
        Raise(changed);
    }

    /// <summary>Removes one key from .env (used when a custom provider is deleted).</summary>
    public void Remove(string name)
    {
        IReadOnlyCollection<string> changed = [];
        lock (_gate)
        {
            var path = DefaultPath;
            if (!File.Exists(path)) return;
            var lines = File.ReadAllText(path, Encoding.UTF8)
                .Split('\n')
                .Select(line => line.TrimEnd('\r'))
                .ToList();
            var kept = new List<string>();
            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    kept.Add(rawLine);
                    continue;
                }
                var eq = trimmed.IndexOf('=');
                if (eq < 0) continue;
                var key = trimmed[..eq].Trim();
                if (key == name) continue;
                kept.Add(rawLine);
            }
            var text = string.Join('\n', kept);
            if (!text.EndsWith('\n')) text += "\n";
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            TryProtect(temp);
            File.Move(temp, path, overwrite: true);
            TryProtect(path);
            if (TryLoad(path, out var loaded))
            {
                changed = ReplaceValues(loaded, Mtime(path));
            }
        }
        Raise(changed);
    }

    private static bool IsEmptyStoredValue(string raw)
    {
        var value = raw;
        if (value.Length >= 2 &&
            ((value.StartsWith('"') && value.EndsWith('"')) ||
             (value.StartsWith('\'') && value.EndsWith('\''))))
        {
            value = value[1..^1];
        }
        return string.IsNullOrWhiteSpace(value);
    }

    private static string Quoted(string value)
    {
        var clean = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Contains('"') ? $"'{clean}'" : $"\"{clean}\"";
    }

    private static bool TryLoad(string path, out Dictionary<string, string> pairs)
    {
        pairs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return true;
        string text;
        try
        {
            text = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception)
        {
            // A concurrent atomic replace or a transient file lock: the caller
            // keeps the previous in-memory dictionary and retries next access.
            return false;
        }
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || !line.Contains('=')) continue;
            var eq = line.IndexOf('=');
            var key = line[..eq].Trim();
            if (key.StartsWith('"') || key.StartsWith('\'')) continue;
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 &&
                ((value.StartsWith('"') && value.EndsWith('"')) ||
                 (value.StartsWith('\'') && value.EndsWith('\''))))
            {
                value = value[1..^1];
            }
            pairs[key] = value;
        }
        return true;
    }

    private void RefreshIfChanged()
    {
        IReadOnlyCollection<string> changed = [];
        lock (_gate)
        {
            var path = DefaultPath;
            var mtime = Mtime(path);
            if (mtime != _lastMtime || _values.Count == 0)
            {
                if (TryLoad(path, out var loaded))
                {
                    changed = ReplaceValues(loaded, mtime);
                }
            }
        }
        Raise(changed);
    }

    /// <summary>Swaps in a freshly read dictionary and returns the names whose
    /// effective value differs. Absent and empty are the same thing (an empty
    /// slot is unconfigured either way). Call with <see cref="_gate"/> held.</summary>
    private IReadOnlyCollection<string> ReplaceValues(Dictionary<string, string> loaded, DateTime mtime)
    {
        var changed = DiffNames(_values, loaded);
        _values = loaded;
        _lastMtime = mtime;
        return changed;
    }

    public static IReadOnlyCollection<string> DiffNames(
        IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        static string Effective(IReadOnlyDictionary<string, string> map, string name) =>
            map.TryGetValue(name, out var value) ? value.Trim() : "";
        return before.Keys.Union(after.Keys, StringComparer.Ordinal)
            .Where(name => Effective(before, name) != Effective(after, name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    private void Raise(IReadOnlyCollection<string> changed)
    {
        if (changed.Count == 0) return;
        Changed?.Invoke(this, new EnvChangedEventArgs(changed));
    }

    private static DateTime Mtime(string path) =>
        File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;

    private void StartWatcher()
    {
        var path = DefaultPath;
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory)) return;
        try
        {
            Directory.CreateDirectory(directory);
            _watcher = new FileSystemWatcher(directory, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _watcher.Changed += OnWatched;
            _watcher.Created += OnWatched;
            _watcher.Renamed += OnWatched;
        }
        catch (Exception)
        {
            // A watcher is convenience; mtime polling in RefreshIfChanged is the truth.
        }
    }

    private void OnWatched(object sender, FileSystemEventArgs e)
    {
        _debounce?.Dispose();
        _debounce = new Timer(_ =>
        {
            try
            {
                IReadOnlyCollection<string> changed = [];
                lock (_gate)
                {
                    if (TryLoad(DefaultPath, out var loaded))
                    {
                        changed = ReplaceValues(loaded, Mtime(DefaultPath));
                    }
                }
                Raise(changed);
            }
            catch (Exception)
            {
                // Ignore a read that races an atomic replace; the next access reloads.
            }
        }, null, 250, Timeout.Infinite);
    }

    /// <summary>
    /// Best-effort credential-file protection. Windows: replace inherited DACL with
    /// current-user full control. Unix (smoke test host): chmod 600.
    /// </summary>
    public static void TryProtect(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var user = WindowsIdentity.GetCurrent().User;
                if (user is null) return;
                var security = new FileSecurity();
                security.SetOwner(user);
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(
                    user, FileSystemRights.FullControl, AccessControlType.Allow));
                new FileInfo(path).SetAccessControl(security);
            }
            else
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch (Exception)
        {
            // The profile directory is already user-scoped; never fail a key save on ACL quirks.
        }
    }

    /// <summary>
    /// Moves the rev. 1 preview data folder ("AI Credit Pulse") to the product
    /// folder ("AI CreditPulse") once. Must run before <see cref="Shared"/> is
    /// first touched. Never overwrites: if both exist, the legacy one is left
    /// alone for the user to inspect. Returns true when a move happened.
    /// </summary>
    public static bool MigrateLegacyDirectory(string? legacyDirectory = null, string? targetDirectory = null)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var legacy = legacyDirectory ?? Path.Combine(root, LegacyFolderName);
        var target = targetDirectory ?? Path.Combine(root, AppFolderName);
        try
        {
            if (!Directory.Exists(legacy) || Directory.Exists(target)) return false;
            Directory.Move(legacy, target);
            return true;
        }
        catch (Exception)
        {
            // Locked or cross-volume: keep using whatever exists; nothing is lost.
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher?.Dispose();
        _debounce?.Dispose();
    }
}

public sealed class EnvChangedEventArgs : EventArgs
{
    public EnvChangedEventArgs(IReadOnlyCollection<string> names) => Names = names;

    /// <summary>The .env names whose effective value changed.</summary>
    public IReadOnlyCollection<string> Names { get; }
}
