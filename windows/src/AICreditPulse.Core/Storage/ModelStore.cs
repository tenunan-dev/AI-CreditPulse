using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using AICreditPulse.Core.Models;
using Microsoft.Data.Sqlite;

namespace AICreditPulse.Core.Storage;

/// <summary>
/// Read-only provider-side credential fallbacks. On Windows these are the same
/// CLI stores the macOS build reads, under %USERPROFILE%; the macOS login
/// keychain is replaced by a read-only Windows Credential Manager probe.
/// </summary>
public static class ModelStore
{
    public static string Home =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Claude Code's config dir: CLAUDE_CONFIG_DIR, else ~/.claude.</summary>
    public static string ClaudeHome => EnvDir("CLAUDE_CONFIG_DIR") ?? Path.Combine(Home, ".claude");

    /// <summary>Codex CLI home: CODEX_HOME, else ~/.codex.</summary>
    public static string CodexHome => EnvDir("CODEX_HOME") ?? Path.Combine(Home, ".codex");

    private static string? EnvDir(string name)
    {
        var value = Environment.GetEnvironmentVariable(name)?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    // ---------------------------------------------------------------- Claude

    public static (string Token, DateTimeOffset? ExpiresAt, string? Plan)? ClaudeCredentials()
    {
        var now = DateTimeOffset.UtcNow;
        var entries = new List<JsonObject>();

        if (ReadJson(Path.Combine(ClaudeHome, ".credentials.json")) is { } file)
        {
            if (file["claudeAiOauth"] is JsonObject entry && entry["accessToken"] is not null)
            {
                entries.Add(entry);
            }
        }
        if (ReadWindowsCredential("Claude Code-credentials") is { } payload &&
            payload["claudeAiOauth"] is JsonObject chainEntry)
        {
            entries.Add(chainEntry);
        }

        var live = new List<JsonObject>();
        var unknown = new List<JsonObject>();
        var expired = new List<JsonObject>();
        foreach (var entry in entries)
        {
            if (Norm.Number(entry["expiresAt"]) is { } millis)
            {
                var expiry = DateTimeOffset.FromUnixTimeMilliseconds((long)millis);
                if (expiry > now) live.Add(entry); else expired.Add(entry);
            }
            else
            {
                unknown.Add(entry);
            }
        }

        var chosen = live.FirstOrDefault() ?? unknown.FirstOrDefault() ?? expired.FirstOrDefault();
        if (chosen is null) return null;
        var token = Norm.Str(chosen["accessToken"]);
        if (string.IsNullOrEmpty(token)) return null;
        DateTimeOffset? expiryAt = Norm.Number(chosen["expiresAt"]) is { } ms
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms)
            : null;
        return (token, expiryAt, Norm.Plan(chosen["subscriptionType"]));
    }

    // ----------------------------------------------------------------- Codex

    public static (string Token, string? AccountId)? CodexAuth()
    {
        if (ReadJson(Path.Combine(CodexHome, "auth.json")) is not { } auth) return null;
        if (auth["tokens"] is not JsonObject tokens) return null;
        var token = Norm.Str(tokens["access_token"]);
        if (string.IsNullOrEmpty(token)) return null;
        return (token, Norm.Str(tokens["account_id"]));
    }

    // ----------------------------------------------------------- CommandCode

    public static string? CommandCodeAuth()
    {
        var env = Environment.GetEnvironmentVariable("COMMAND_CODE_API_KEY")?.Trim();
        if (!string.IsNullOrEmpty(env)) return env;
        foreach (var name in new[] { "auth.json", "auth.local.json", "auth.staging.json" })
        {
            if (ReadJson(Path.Combine(Home, ".commandcode", name)) is not { } auth) continue;
            if (Norm.Str(auth["apiKey"]) is { Length: > 0 } key) return key;
            if (auth["tokens"] is JsonObject tokens &&
                Norm.Str(tokens["access_token"]) is { Length: > 0 } token)
            {
                return token;
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ Z.ai

    /// <summary>Z.ai keys discovered in local coding agents, best first; read-only.</summary>
    public static IReadOnlyList<string> ZaiKeys()
    {
        var keys = new List<string>();
        void Add(string? key)
        {
            if (!string.IsNullOrWhiteSpace(key) && !keys.Contains(key)) keys.Add(key);
        }

        if (ReadJson(Path.Combine(Home, ".zcode", "cli", "config.json")) is { } zcode)
        {
            if (zcode["provider"]?["zai"]?["options"] is JsonObject options)
            {
                Add(Norm.Str(options["apiKey"]));
            }
            if (zcode["mcp"]?["servers"] is JsonObject servers)
            {
                foreach (var (_, value) in servers)
                {
                    if (value?["env"]?["Z_AI_API_KEY"] is JsonNode envKey)
                    {
                        Add(Norm.Str(envKey));
                    }
                }
            }
        }

        foreach (var authPath in OpenCodeAuthPaths())
        {
            if (ReadJson(authPath)?["zai"] is JsonObject zai)
            {
                Add(Norm.Str(zai["key"]));
                Add(Norm.Str(zai["access"]));
            }
        }

        foreach (var configPath in OpenCodeConfigPaths())
        {
            if (ReadJson(configPath)?["provider"]?["zai"]?["options"] is JsonObject options)
            {
                Add(Norm.Str(options["apiKey"]));
            }
        }
        return keys;
    }

    private static IEnumerable<string> OpenCodeAuthPaths()
    {
        yield return Path.Combine(Home, ".local", "share", "opencode", "auth.json");
        foreach (var root in OpencodeDataRoots())
        {
            yield return Path.Combine(root, "auth.json");
        }
    }

    private static IEnumerable<string> OpenCodeConfigPaths()
    {
        yield return Path.Combine(Home, ".config", "opencode", "opencode.json");
        foreach (var root in OpencodeDataRoots())
        {
            yield return Path.Combine(root, "opencode.json");
        }
    }

    private static IEnumerable<string> OpencodeDataRoots()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(appData))
        {
            yield return Path.Combine(appData, "opencode");
        }
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            yield return Path.Combine(localAppData, "opencode");
        }
    }

    // -------------------------------------------------------------- OpenCode

    /// <summary>
    /// OpenCode credentials for the usage API: the v2 SQLite store first, then
    /// the v1 auth.json. Expired OAuth logins are withheld and reported.
    /// </summary>
    public static (List<string> Tokens, bool LoginExpired, Dictionary<string, string> Servers)
        OpenCodeCredentials()
    {
        var tokens = new List<string>();
        var servers = new Dictionary<string, string>(StringComparer.Ordinal);
        var loginExpired = false;

        void Append(string? token, string? server)
        {
            if (string.IsNullOrWhiteSpace(token) || tokens.Contains(token)) return;
            tokens.Add(token);
            if (!string.IsNullOrWhiteSpace(server)) servers[token] = server;
        }

        void Consume(JsonObject entry)
        {
            var server = Norm.Str(entry["metadata"]?["server"]);
            if (Norm.Str(entry["type"]) == "oauth")
            {
                if (Norm.Number(entry["expires"]) is { } raw)
                {
                    var expiry = DateTimeOffset.FromUnixTimeMilliseconds((long)raw);
                    if (expiry <= DateTimeOffset.UtcNow)
                    {
                        loginExpired = true;
                        return;
                    }
                }
                Append(Norm.Str(entry["access"]), server);
            }
            else
            {
                Append(Norm.Str(entry["key"]), server);
            }
        }

        foreach (var value in OpenCodeSqliteCredentialValues())
        {
            try
            {
                if (JsonNode.Parse(value) is JsonObject entry) Consume(entry);
            }
            catch (Exception)
            {
                // A malformed row is not a credential.
            }
        }

        foreach (var authPath in OpenCodeAuthPaths())
        {
            if (ReadJson(authPath) is not { } auth) continue;
            foreach (var section in new[] { "opencode-go", "opencode" })
            {
                if (auth[section] is JsonObject entry) Consume(entry);
            }
        }

        return (tokens, loginExpired, servers);
    }

    private static IEnumerable<string> OpenCodeSqliteCredentialValues()
    {
        var candidates = new List<string>
        {
            Path.Combine(Home, ".local", "share", "opencode", "opencode.db"),
        };
        candidates.AddRange(OpencodeDataRoots().Select(root => Path.Combine(root, "opencode.db")));

        var values = new List<string>();
        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(path)) continue;
            try
            {
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadOnly,
                    Cache = SqliteCacheMode.Shared,
                };
                using var connection = new SqliteConnection(builder.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT value FROM credential
                    WHERE active = 1 AND integration_id IN ('opencode', 'opencode-go')
                    """;
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0)) values.Add(reader.GetString(0));
                }
                if (values.Count > 0) break;
            }
            catch (Exception)
            {
                // Missing table/schema or a locked database: try the next store.
            }
        }
        foreach (var value in values) yield return value;
    }

    // ------------------------------------------------------------------ Nous

    public static (string Token, string? PortalBaseUrl)? NousCredential()
    {
        var homes = new List<string>();
        foreach (var candidate in new[]
                 {
                     Environment.GetEnvironmentVariable("HERMES_HOME"),
                     Environment.GetEnvironmentVariable("HERMES_PROFILE_HOME"),
                     Path.Combine(Home, ".hermes"),
                 })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && !homes.Contains(candidate))
            {
                homes.Add(candidate);
            }
        }

        // A provider section entry can be an object (providers.nous) or an array
        // of credential entries (credential_pool.nous), so keep the raw node.
        var merged = new Dictionary<string, Dictionary<string, JsonNode>>(StringComparer.Ordinal);
        foreach (var home in homes)
        {
            if (ReadJson(Path.Combine(home, "auth.json")) is not { } data) continue;
            foreach (var section in new[] { "providers", "credential_pool" })
            {
                if (data[section] is not JsonObject source) continue;
                var target = merged.TryGetValue(section, out var existing)
                    ? existing
                    : merged[section] = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
                foreach (var (key, value) in source)
                {
                    if (value is null || target.ContainsKey(key)) continue;
                    target[key] = value;
                }
            }
        }

        JsonObject? entry = null;
        if (merged.TryGetValue("providers", out var providers) &&
            providers.TryGetValue("nous", out var directNode) &&
            directNode is JsonObject direct &&
            !string.IsNullOrWhiteSpace(Norm.Str(direct["access_token"])))
        {
            entry = direct;
        }
        if (entry is null &&
            merged.TryGetValue("credential_pool", out var pool) &&
            pool.TryGetValue("nous", out var poolNode))
        {
            if (poolNode is JsonArray poolArray)
            {
                entry = poolArray.OfType<JsonObject>()
                    .FirstOrDefault(item => !string.IsNullOrWhiteSpace(Norm.Str(item["access_token"])));
            }
            else if (poolNode is JsonObject poolObject &&
                     !string.IsNullOrWhiteSpace(Norm.Str(poolObject["access_token"])))
            {
                entry = poolObject;
            }
        }
        if (entry is null) return null;
        var token = Norm.Str(entry["access_token"]);
        if (string.IsNullOrWhiteSpace(token)) return null;
        return (token, Norm.Str(entry["portal_base_url"]));
    }

    // --------------------------------------------------------------- generic

    public static JsonObject? ReadJson(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ------------------------------------------- Windows Credential Manager
    // Read-only generic-credential probe. The macOS build shells out to
    // /usr/bin/security; this is the Windows analogue for Claude Code's login.

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree(IntPtr credential);

    private static JsonObject? ReadWindowsCredential(string target)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (!CredRead(target, 1, 0, out var pointer)) return null;
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            if (credential.CredentialBlobSize == 0 || credential.CredentialBlob == IntPtr.Zero) return null;
            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode })
            {
                try
                {
                    var text = encoding.GetString(bytes).TrimEnd('\0');
                    if (JsonNode.Parse(text) is JsonObject obj) return obj;
                }
                catch (Exception)
                {
                    // Try the next encoding.
                }
            }
            return null;
        }
        finally
        {
            CredFree(pointer);
        }
    }
}
