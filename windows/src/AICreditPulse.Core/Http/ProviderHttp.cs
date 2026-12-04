using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AICreditPulse.Core.Http;

public sealed class HttpStatusException : Exception
{
    public int Status { get; }
    public HttpStatusException(int status) : base($"HTTP {status}") => Status = status;
}

/// <summary>
/// Shared HTTP + TTL cache layer — the port of the Swift <c>ProviderHTTP</c>.
/// Error vocabulary is fixed: only reasons this module authors may reach the UI.
/// </summary>
public static class ProviderHttp
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(120);
    public const string UserAgent = "aicreditpulse-win/0.2.0";

    private static HttpClient Client = CreateClient(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    });

    private static HttpClient CreateClient(HttpMessageHandler handler) =>
        new(handler) { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>
    /// Test seam: route every provider request through <paramref name="handler"/>
    /// (the smoke suite uses canned provider responses; no network is touched).
    /// </summary>
    public static void UseHandlerForTesting(HttpMessageHandler handler)
    {
        Client = CreateClient(handler);
        Cache.Clear();
    }

    private sealed class CacheEntry
    {
        public required DateTimeOffset StoredAt { get; init; }
        public required object Value { get; init; }
        /// <summary>Survives a user "Refresh now" (billable probes keep their TTL).</summary>
        public bool Sticky { get; init; }
    }

    private sealed class CachedFailure
    {
        public required string Reason { get; init; }
    }

    private static readonly ConcurrentDictionary<string, CacheEntry> Cache = new();
    private static readonly object CacheLock = new();

    /// <summary>
    /// Clears cached provider responses. Sticky entries (billable probes such as
    /// the Z.ai 1-token chat) are kept unless <paramref name="includeSticky"/>.
    /// </summary>
    public static void ClearCache(bool includeSticky = false)
    {
        if (includeSticky)
        {
            Cache.Clear();
            return;
        }
        foreach (var (key, entry) in Cache)
        {
            if (!entry.Sticky) Cache.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Drops every cache entry for one provider, sticky ones included: used when
    /// that provider's credential changed, so stale answers for the old key go.
    /// Matches the key itself and any "key:route" sub-entries.
    /// </summary>
    public static void Invalidate(string cacheKeyPrefix)
    {
        foreach (var key in Cache.Keys)
        {
            if (key == cacheKeyPrefix || key.StartsWith(cacheKeyPrefix + ":", StringComparison.Ordinal))
            {
                Cache.TryRemove(key, out _);
            }
        }
    }

    public static bool IsCached(string key) => Cache.ContainsKey(key);

    public static async Task<JsonNode?> GetAsync(
        string url,
        IReadOnlyDictionary<string, string>? headers = null,
        TimeSpan? timeout = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        ApplyHeaders(request, headers);
        return await SendAsync(request, timeout);
    }

    public static async Task<JsonNode?> PostAsync(
        string url,
        IReadOnlyDictionary<string, string>? headers,
        JsonObject body,
        TimeSpan? timeout = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        ApplyHeaders(request, headers);
        return await SendAsync(request, timeout);
    }

    /// <summary>
    /// POST whose HTTP-error status is returned, not thrown: the Z.ai PAYG probe
    /// classifies a documented error envelope. Transport failures still throw.
    /// </summary>
    public static async Task<(int Status, JsonNode? Json)> PostRawAsync(
        string url,
        IReadOnlyDictionary<string, string>? headers,
        JsonObject body,
        TimeSpan? timeout = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        ApplyHeaders(request, headers);
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        var text = await response.Content.ReadAsStringAsync(cts.Token);
        JsonNode? json = null;
        try { json = text.Length == 0 ? null : JsonNode.Parse(text); }
        catch (JsonException) { }
        return ((int)response.StatusCode, json);
    }

    private static void ApplyHeaders(HttpRequestMessage request, IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null) return;
        foreach (var (key, value) in headers)
        {
            if (key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                request.Content?.Headers.Remove("Content-Type");
                request.Content?.Headers.TryAddWithoutValidation("Content-Type", value);
            }
            else
            {
                request.Headers.TryAddWithoutValidation(key, value);
            }
        }
    }

    private static async Task<JsonNode?> SendAsync(HttpRequestMessage request, TimeSpan? timeout)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpStatusException((int)response.StatusCode);
        }
        var text = await response.Content.ReadAsStringAsync(cts.Token);
        if (text.Length == 0) return null;
        return JsonNode.Parse(text);
    }

    private static readonly HashSet<string> AuthoredReasons =
    [
        "provider request timed out",
        "provider unreachable",
        "provider data unavailable",
        "no OAuth token",
        "no access token",
        "no API key",
        "no apiKey in auth.json",
        "no ~/.codex/auth.json",
        "no ~/.commandcode/auth.json",
        "token expired — run `claude` once to refresh",
        "no console session cookie",
        "console session expired - re-paste the cookie",
        "OpenCode login expired — run `opencode auth login`",
        "OpenCode credential refused or expired — run `opencode auth login`, or create a key in OpenCode Console",
        "no Command Code login — run `commandcode login`",
        "JSON path found no number",
        "bad URL in custom provider settings",
    ];

    /// <summary>Passes through only text this module authored; anything else falls back.</summary>
    public static string Sanitized(string text, string fallback = "provider data unavailable")
    {
        if (AuthoredReasons.Contains(text)) return text;
        const string prefix = "provider request failed (HTTP";
        if (text.StartsWith(prefix, StringComparison.Ordinal) && text.EndsWith(')'))
        {
            var digits = text[prefix.Length..^1].Trim();
            if (digits.Length == 3 && digits.All(char.IsDigit)) return text;
        }
        return fallback;
    }

    /// <summary>Maps a thrown error into the safe vocabulary.</summary>
    public static string Safe(Exception error) => error switch
    {
        HttpStatusException http => $"provider request failed (HTTP {http.Status})",
        TaskCanceledException => "provider request timed out",
        TimeoutException => "provider request timed out",
        HttpRequestException => "provider unreachable",
        IOException => "provider unreachable",
        _ => "provider data unavailable",
    };

    public sealed class FetchResult<T>
    {
        public bool Ok { get; init; }
        public T? Value { get; init; }
        public string? Error { get; init; }

        public static FetchResult<T> Success(T value) => new() { Ok = true, Value = value };
        public static FetchResult<T> Failure(string error) => new() { Ok = false, Error = error };
    }

    /// <summary>
    /// Fresh-past-TTL read + fetch on miss. A failure is cached too, so a dead
    /// provider does not hammer its API.
    /// </summary>
    public static async Task<FetchResult<T>> CachedAsync<T>(
        string key,
        Func<Task<T>> fetch,
        TimeSpan? ttl = null,
        bool sticky = false)
    {
        var effectiveTtl = ttl ?? DefaultTtl;
        if (Cache.TryGetValue(key, out var hit))
        {
            lock (CacheLock)
            {
                if (DateTimeOffset.UtcNow - hit.StoredAt < effectiveTtl)
                {
                    return hit.Value switch
                    {
                        T value => FetchResult<T>.Success(value),
                        CachedFailure failure => FetchResult<T>.Failure(failure.Reason),
                        _ => FetchResult<T>.Failure("provider data unavailable"),
                    };
                }
            }
        }

        try
        {
            var value = await fetch();
            Cache[key] = new CacheEntry { StoredAt = DateTimeOffset.UtcNow, Value = value!, Sticky = sticky };
            return FetchResult<T>.Success(value);
        }
        catch (Exception error)
        {
            var reason = Safe(error);
            Cache[key] = new CacheEntry
            {
                StoredAt = DateTimeOffset.UtcNow,
                Value = new CachedFailure { Reason = reason },
                Sticky = sticky,
            };
            return FetchResult<T>.Failure(reason);
        }
    }

    /// <summary>The stored instant of a key — the observedAt anchor for derived windows.</summary>
    public static DateTimeOffset? ObservedAt(string key) =>
        Cache.TryGetValue(key, out var entry) ? entry.StoredAt : null;
}
