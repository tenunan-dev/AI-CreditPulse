using System.Globalization;
using System.Text.Json.Nodes;
using AICreditPulse.Core.Http;
using AICreditPulse.Core.Models;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.Core.Providers;

/// <summary>DeepSeek prepaid wallet via GET api.deepseek.com/user/balance.</summary>
public sealed class DeepSeekAdapter : IProviderAdapter
{
    public string Id => "deepseek";
    public string Label => "DeepSeek";
    public ProviderKind Kind => ProviderKind.Balance;
    public string Unit => "USD";
    public IReadOnlyList<string> CredentialHints => ["DEEPSEEK_API_KEY"];

    public async Task<ProviderResult> FetchAsync()
    {
        var key = EnvStore.Shared.Key("DEEPSEEK_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "no API key");
        }

        var outcome = await ProviderHttp.CachedAsync("deepseek", () =>
            ProviderHttp.GetAsync("https://api.deepseek.com/user/balance",
                new Dictionary<string, string> { ["Authorization"] = $"Bearer {key}" }));

        if (!outcome.Ok || outcome.Value is null ||
            outcome.Value["balance_infos"] is not JsonArray infos ||
            infos.Count == 0 || infos[0] is not JsonObject balance)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit,
                outcome.Error ?? "provider data unavailable");
        }

        var currency = Norm.Str(balance["currency"])?.ToUpperInvariant() ?? "USD";
        var unit = currency is "USD" or "CNY" ? currency : "USD";
        return new ProviderResult
        {
            Id = Id,
            Label = Label,
            Kind = Kind,
            Value = Norm.Number(balance["total_balance"]),
            Unit = unit,
            Detail = $"avail {Norm.Text(balance["granted_balance"])}, pending {Norm.Text(balance["topped_up_balance"])}",
            Ok = true,
        };
    }
}

/// <summary>
/// OpenRouter wallet + per-key limits via /api/v1/credits and /api/v1/key under
/// one cache entry. The wallet is the headline; the key ceiling informs
/// limit_reached/unlimited only.
/// </summary>
public sealed class OpenRouterAdapter : IProviderAdapter
{
    public string Id => "openrouter";
    public string Label => "OpenRouter";
    public ProviderKind Kind => ProviderKind.Balance;
    public string Unit => "USD";
    public IReadOnlyList<string> CredentialHints => ["OPENROUTER_API_KEY"];

    public async Task<ProviderResult> FetchAsync()
    {
        var key = EnvStore.Shared.Key("OPENROUTER_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "no API key");
        }

        var headers = new Dictionary<string, string> { ["Authorization"] = $"Bearer {key}" };
        var outcome = await ProviderHttp.CachedAsync("openrouter", async () =>
        {
            var results = new Dictionary<string, ProviderHttp.FetchResult<JsonNode?>>(StringComparer.Ordinal);
            foreach (var (name, url) in new[]
                     {
                         ("credits", "https://openrouter.ai/api/v1/credits"),
                         ("key", "https://openrouter.ai/api/v1/key"),
                     })
            {
                // Each endpoint fails independently: a 403 on /credits (management
                // key required) must not cost the /key row.
                results[name] = await ProviderHttp.CachedAsync($"openrouter:{name}",
                    () => ProviderHttp.GetAsync(url, headers));
            }
            return results;
        });

        if (!outcome.Ok || outcome.Value is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit,
                outcome.Error ?? "provider data unavailable");
        }

        var credits = outcome.Value["credits"];
        var keyResult = outcome.Value["key"];
        // Both routes answer {"data": {...}}. The Swift original reads
        // wrapper["data"]["data"] only because its first "data" is its own
        // {ok, data} bundle wrapper; here Value is already the payload, so the
        // provider object is ONE level down. (Rev. 1 read two levels and the row
        // could never see a wallet.)
        var creditData = credits.Value?["data"] as JsonObject ?? new JsonObject();
        var keyData = keyResult.Value?["data"] as JsonObject ?? new JsonObject();

        var totalCredits = Norm.Number(creditData["total_credits"]);
        var totalUsage = Norm.Number(creditData["total_usage"]);
        var hasCredits = credits.Ok && totalCredits is not null && totalUsage is not null;
        var hasKey = keyResult.Ok && keyData.Count > 0;

        if (!hasCredits && !hasKey)
        {
            var reason = !credits.Ok ? credits.Error : keyResult.Error;
            return ProviderResult.Unavailable(Id, Label, Kind, Unit,
                reason ?? "provider data unavailable");
        }

        var detail = hasCredits
            ? $"granted ${Fmt(totalCredits!.Value)} / used ${Fmt(totalUsage!.Value)}"
            : "credit unavailable" + (Norm.Number(keyData["usage"]) is { } keySpend
                ? $" - key spend ${Fmt(keySpend)}"
                : "");

        var windows = new List<string>();
        foreach (var (label, field) in new[]
                 {
                     ("24h", "usage_daily"),
                     ("7d", "usage_weekly"),
                     ("30d", "usage_monthly"),
                 })
        {
            if (Norm.Number(keyData[field]) is { } value)
            {
                windows.Add($"{label} ${Fmt(value)}");
            }
        }
        if (windows.Count > 0) detail += " · key " + string.Join(" · ", windows);

        var keyRemaining = Norm.Number(keyData["limit_remaining"]);
        var keyLimit = Norm.Number(keyData["limit"]);
        if (keyLimit is { } limit)
        {
            if (keyRemaining is null)
            {
                keyRemaining = Norm.Number(keyData["usage"]) is { } used ? limit - used : null;
            }
            var left = keyRemaining is { } remaining ? Fmt(remaining) : "?";
            detail += $" · key limit ${Fmt(limit)}, ${left} left";
        }

        var wallet = hasCredits ? totalCredits!.Value - totalUsage!.Value : (double?)null;
        var unlimited = hasCredits && hasKey && keyData["limit"] is null;
        var limitReached = wallet is > 0 && keyRemaining is <= 0;
        return new ProviderResult
        {
            Id = Id,
            Label = Label,
            Kind = Kind,
            Value = wallet,
            Unit = Unit,
            Detail = detail,
            Ok = true,
            LimitReached = limitReached,
            Unlimited = unlimited,
        };
    }

    private static string Fmt(double value) =>
        value.ToString("0.00", CultureInfo.InvariantCulture);
}
