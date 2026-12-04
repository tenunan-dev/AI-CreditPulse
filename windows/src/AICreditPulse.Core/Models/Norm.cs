using System.Globalization;
using System.Text.Json.Nodes;

namespace AICreditPulse.Core.Models;

/// <summary>
/// Field normalization — ports the Swift <c>Norm</c> helpers (themselves ports of
/// the Hermes plugin's <c>_number / _text / _plan / _iso_date</c>).
/// </summary>
public static class Norm
{
    /// <summary>Finite number from any JSON value; booleans are never quantities.</summary>
    public static double? Number(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.TryGetValue<bool>(out _)) return null;
        if (value.TryGetValue<double>(out var d)) return double.IsFinite(d) ? d : null;
        if (value.TryGetValue<decimal>(out var m)) return (double)m;
        if (value.TryGetValue<long>(out var l)) return l;
        if (value.TryGetValue<int>(out var i)) return i;
        if (value.TryGetValue<string>(out var s) &&
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
            double.IsFinite(parsed))
        {
            return parsed;
        }
        // JsonValue.Create(int) is not always convertible through TryGetValue<double>;
        // its JSON text is still a plain number, so use that as the last resort.
        var raw = value.ToJsonString();
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var fallback) &&
               double.IsFinite(fallback)
            ? fallback
            : null;
    }

    /// <summary>Compact display number: "?" when absent, no float noise.</summary>
    public static string Text(JsonNode? node)
    {
        var n = Number(node);
        if (n is null) return "?";
        return Text(n.Value);
    }

    public static string Text(double n)
    {
        var s = n.ToString("0.##", CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(s) ? "0" : s;
    }

    public static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    public static bool? Bool(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    public static JsonObject Obj(JsonNode? node) => node as JsonObject ?? new JsonObject();

    public static JsonArray Arr(JsonNode? node) => node as JsonArray ?? new JsonArray();

    public static IEnumerable<JsonObject> Objects(JsonNode? node)
    {
        if (node is not JsonArray array) yield break;
        foreach (var item in array)
        {
            if (item is JsonObject obj) yield return obj;
        }
    }

    /// <summary>Plan name from a string or {"name": ...}; never stringify other objects.</summary>
    public static string? Plan(JsonNode? node)
    {
        if (node is JsonObject obj) node = obj["name"];
        var s = Str(node)?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        return s.Length > 100 ? s[..100] : s;
    }

    /// <summary>Parse an ISO date / unix seconds into a UTC instant.</summary>
    public static DateTimeOffset? Date(JsonNode? node)
    {
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out _)) return null;
            if (value.TryGetValue<string>(out var s))
            {
                s = s.Trim();
                if (s.Length == 0) return null;
                if (s.Length == 10 &&
                    DateTimeOffset.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day))
                {
                    return day;
                }
                if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                {
                    return parsed;
                }
                // A numeric string is still a unix timestamp (the plugin's
                // _iso_date accepts numbers and numeric strings alike).
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric) &&
                    double.IsFinite(numeric))
                {
                    var seconds = Math.Abs(numeric) >= 1e11 ? numeric / 1000 : numeric;
                    return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000));
                }
                return null;
            }
            if (Number(node) is { } n)
            {
                var seconds = Math.Abs(n) >= 1e11 ? n / 1000 : n;
                return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000));
            }
        }
        return null;
    }

    public static bool IsFuture(JsonNode? node) =>
        Date(node) is { } d && d > DateTimeOffset.UtcNow;

    /// <summary>Reset instant from a window object ("resets_at" family or reset_after_seconds).</summary>
    public static DateTimeOffset? Reset(JsonObject? window, DateTimeOffset? observedAt = null)
    {
        if (window is null) return null;
        foreach (var field in new[] { "resets_at", "reset_at", "resetsAt", "resetAt" })
        {
            if (!window.ContainsKey(field)) continue;
            if (Number(window[field]) is { } n && n <= 0) continue;
            if (Date(window[field]) is { } d) return d;
        }
        if (Number(window["reset_after_seconds"]) is { } seconds && seconds > 0)
        {
            return (observedAt ?? DateTimeOffset.UtcNow).AddSeconds(seconds);
        }
        return null;
    }

    public static string DayOnly(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Python truthiness over JSON, for cancelled_at-style flags.</summary>
    public static bool Truthy(JsonNode? node)
    {
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var b)) return b;
            if (Number(node) is { } n) return n != 0;
            if (value.TryGetValue<string>(out var s)) return !string.IsNullOrWhiteSpace(s);
        }
        return false;
    }
}
