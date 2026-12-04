using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AICreditPulse.Core.Http;
using AICreditPulse.Core.Models;

namespace AICreditPulse.Core.Storage;

/// <summary>
/// A user-defined provider: any OpenAI-style (Bearer) or Anthropic-style
/// (x-api-key) endpoint exposing balance/usage as JSON. The user supplies the
/// URL and dot paths to the number.
/// </summary>
public sealed class CustomProviderConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"openai" | "anthropic"</summary>
    public string AuthStyle { get; set; } = "openai";
    public string Url { get; set; } = "";
    public string RemainingPath { get; set; } = "";
    public string? LimitPath { get; set; }
    /// <summary>True: the path reports a percent REMAINING, not an amount.</summary>
    public bool ReportsPercentLeft { get; set; }
    public string Unit { get; set; } = "USD";

    [JsonIgnore]
    public string EnvKey =>
        "CUSTOM_" + Id.ToUpperInvariant().Replace('-', '_') + "_API_KEY";

    public static string Slug(string name)
    {
        var cleaned = System.Text.RegularExpressions.Regex
            .Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-")
            .Trim('-');
        return cleaned.Length == 0 ? "custom" : cleaned[..Math.Min(24, cleaned.Length)];
    }

    public CustomProviderConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        AuthStyle = AuthStyle,
        Url = Url,
        RemainingPath = RemainingPath,
        LimitPath = LimitPath,
        ReportsPercentLeft = ReportsPercentLeft,
        Unit = Unit,
    };
}

/// <summary>Persistence for custom providers: custom_providers.json next to .env.</summary>
public static class CustomProviderStore
{
    public static string Url => Path.Combine(EnvStore.DataDirectory, "custom_providers.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static IReadOnlyList<CustomProviderConfig> Load()
    {
        try
        {
            if (!File.Exists(Url)) return Array.Empty<CustomProviderConfig>();
            return JsonSerializer.Deserialize<List<CustomProviderConfig>>(
                File.ReadAllText(Url, Encoding.UTF8), Options) ?? [];
        }
        catch (Exception)
        {
            return Array.Empty<CustomProviderConfig>();
        }
    }

    public static void Save(IReadOnlyList<CustomProviderConfig> configs)
    {
        Directory.CreateDirectory(EnvStore.DataDirectory);
        var temp = Url + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, JsonSerializer.Serialize(configs, Options), new UTF8Encoding(false));
        EnvStore.TryProtect(temp);
        File.Move(temp, Url, overwrite: true);
        EnvStore.TryProtect(Url);
    }
}

/// <summary>Resolve a dot path ("data.total_credits", "usage[0].limit") into JSON.</summary>
public static class JsonPath
{
    public static JsonNode? Resolve(string path, JsonNode? root)
    {
        JsonNode? cursor = root;
        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var open = segment.IndexOf('[');
            if (open >= 0)
            {
                var head = segment[..open];
                if (head.Length > 0)
                {
                    cursor = Child(cursor, head);
                    if (cursor is null) return null;
                }
                var tail = segment[open..].Replace("]", "");
                foreach (var indexPart in tail.Split('[', StringSplitOptions.RemoveEmptyEntries))
                {
                    cursor = Child(cursor, indexPart);
                    if (cursor is null) return null;
                }
            }
            else
            {
                cursor = Child(cursor, segment);
                if (cursor is null) return null;
            }
        }
        return cursor;
    }

    private static JsonNode? Child(JsonNode? node, string key)
    {
        if (node is JsonObject obj) return obj[key];
        if (node is JsonArray array && int.TryParse(key, out var index) &&
            index >= 0 && index < array.Count)
        {
            return array[index];
        }
        return null;
    }
}

public sealed class CustomProviderAdapter : IProviderAdapter
{
    public CustomProviderConfig Config { get; }
    public CustomProviderAdapter(CustomProviderConfig config) => Config = config;

    public string Id => Config.Id;
    public string Label => Config.Name;
    public ProviderKind Kind => Config.ReportsPercentLeft ? ProviderKind.Usage : ProviderKind.Balance;
    public string Unit => Config.ReportsPercentLeft ? "%" : Config.Unit;
    public IReadOnlyList<string> CredentialHints => [Config.EnvKey];

    public async Task<ProviderResult> FetchAsync()
    {
        var key = EnvStore.Shared.Key(Config.EnvKey)?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "no API key");
        }
        if (!Uri.TryCreate(Config.Url, UriKind.Absolute, out var target) ||
            (target.Scheme != "https" && target.Scheme != "http"))
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "bad URL in custom provider settings");
        }

        var headers = Config.AuthStyle == "anthropic"
            ? new Dictionary<string, string>
            {
                ["x-api-key"] = key,
                ["anthropic-version"] = "2023-06-01",
            }
            : new Dictionary<string, string> { ["Authorization"] = $"Bearer {key}" };

        var outcome = await ProviderHttp.CachedAsync($"custom-{Id}",
            () => ProviderHttp.GetAsync(Config.Url, headers));
        if (!outcome.Ok || outcome.Value is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit,
                outcome.Error ?? "provider data unavailable");
        }

        var remaining = Norm.Number(JsonPath.Resolve(Config.RemainingPath, outcome.Value));
        if (remaining is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "JSON path found no number");
        }

        if (Config.ReportsPercentLeft)
        {
            var pct = Math.Clamp(remaining.Value, 0, 100);
            var limit = Config.LimitPath is { Length: > 0 } limitPath
                ? Norm.Number(JsonPath.Resolve(limitPath, outcome.Value))
                : null;
            return new ProviderResult
            {
                Id = Id,
                Label = Label,
                Kind = ProviderKind.Usage,
                Value = pct,
                Unit = "%",
                Detail = limit is { } l ? $"limit {l:0.0}%" : "",
                Ok = true,
                PrimaryUsagePercent = pct,
                LimitReached = pct <= 0,
                UsageSemantics = UsageSemantics.Left,
            };
        }

        double? amountLimit = null;
        if (Config.LimitPath is { Length: > 0 } amountLimitPath)
        {
            amountLimit = Norm.Number(JsonPath.Resolve(amountLimitPath, outcome.Value));
        }
        var detailText = amountLimit is { } al
            ? $"limit {Norm.Text(al)}"
            : Config.LimitPath is { Length: > 0 } ? "limit missing" : "";
        return new ProviderResult
        {
            Id = Id,
            Label = Label,
            Kind = ProviderKind.Balance,
            Value = remaining,
            Unit = Unit,
            Detail = detailText,
            Ok = true,
            LimitReached = remaining <= 0,
        };
    }
}
