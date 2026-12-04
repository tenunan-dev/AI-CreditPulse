using System.Globalization;
using System.Text.Json.Nodes;
using AICreditPulse.Core.Http;
using AICreditPulse.Core.Models;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.Core.Providers;

/// <summary>
/// CommandCode — credits, the monthly billing period and period consumption.
/// All three routes sample under ONE cache entry: the monthly gauge mixes
/// numbers from two routes and separate TTLs could pair a fresh grant with the
/// previous period's consumption across a rollover.
/// </summary>
public sealed class CommandCodeAdapter : IProviderAdapter
{
    public string Id => "commandcode";
    public string Label => "CommandCode";
    public ProviderKind Kind => ProviderKind.Balance;
    public string Unit => "credits";
    public IReadOnlyList<string> CredentialHints => [];

    private sealed class Sample
    {
        public JsonObject? Credits { get; set; }
        public JsonObject? Subscription { get; set; }
        public JsonObject? Usage { get; set; }
        public Dictionary<string, string> Faults { get; } = new(StringComparer.Ordinal);
    }

    public async Task<ProviderResult> FetchAsync()
    {
        var token = ModelStore.CommandCodeAuth();
        if (string.IsNullOrWhiteSpace(token))
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit,
                "no Command Code login — run `commandcode login`");
        }
        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {token}",
            ["Content-Type"] = "application/json",
            ["User-Agent"] = "cli",
            ["x-command-code-version"] = "1.53.0",
        };

        var outcome = await ProviderHttp.CachedAsync("commandcode", async () =>
        {
            var sample = new Sample();
            foreach (var (name, path) in new[]
                     {
                         ("credits", "billing/credits"),
                         ("subscription", "billing/subscriptions"),
                         ("usage", "usage/summary"),
                     })
            {
                try
                {
                    var payload = await ProviderHttp.GetAsync(
                        "https://api.commandcode.ai/alpha/" + path, headers) as JsonObject;
                    switch (name)
                    {
                        case "credits": sample.Credits = payload; break;
                        case "subscription": sample.Subscription = payload; break;
                        default: sample.Usage = payload; break;
                    }
                }
                catch (Exception error)
                {
                    sample.Faults[name] = ProviderHttp.Safe(error);
                }
            }
            return sample;
        });

        if (!outcome.Ok || outcome.Value is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }
        var data = outcome.Value;
        var balancePayload = data.Credits ?? new JsonObject();
        var credits = balancePayload["credits"] as JsonObject;
        if (credits is null || credits.Count == 0)
        {
            var reason = data.Faults.GetValueOrDefault("credits") ??
                         data.Faults.Values.FirstOrDefault() ??
                         "provider data unavailable";
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, reason);
        }

        var total = new[] { "monthlyCredits", "purchasedCredits", "freeCredits" }
            .Sum(field => Norm.Number(credits[field]) ?? 0);

        var windowLimits = Norm.Obj(balancePayload["windowLimits"]);
        var five = Norm.Obj(windowLimits["fiveHour"]);
        var weekly = Norm.Obj(windowLimits["weekly"]);
        var subscriptionData = (data.Subscription?["data"] as JsonObject) ?? new JsonObject();
        var summary = data.Usage ?? new JsonObject();
        var periodEnd = Norm.Date(subscriptionData["currentPeriodEnd"]);

        double? Percent(JsonObject window)
        {
            var used = Norm.Number(window["used"]);
            var cap = Norm.Number(window["cap"]);
            return used is not null && cap is > 0 ? used.Value / cap.Value * 100 : null;
        }

        bool Hit(JsonObject window)
        {
            if (Norm.Bool(window["exceeded"]) == true) return true;
            return Norm.Bool(windowLimits["limited"]) == true &&
                   Percent(window) is { } p && p >= 100;
        }

        var detail = $"5h {Norm.Text(five["used"])}/{Norm.Text(five["cap"])} credits, " +
                     $"weekly cap {Norm.Text(weekly["cap"])} credits";

        // The API publishes no monthly cap. Derive the period grant from the two
        // numbers it does report (remaining + consumed), guarded by a live,
        // billing-period-scoped summary.
        var basis = (Norm.Str(summary["periodBasis"]) ?? "").Trim().ToLowerInvariant();
        var consumed = basis == "billing-period" ? Norm.Number(summary["totalMonthlyCredits"]) : null;
        var remaining = Norm.Number(credits["monthlyCredits"]);
        double? monthlyPct = null;
        if (periodEnd is { } end && end > DateTimeOffset.UtcNow &&
            consumed is { } c && remaining is { } r && c + r > 0)
        {
            monthlyPct = Math.Round(Math.Clamp(c / (c + r) * 100, 0, 100) * 10,
                MidpointRounding.AwayFromZero) / 10;
        }

        var plan = Norm.Plan(subscriptionData["planId"]);
        if (plan is not null) detail += $", plan {plan}";
        var fallbackRenewal = (balancePayload["subscription"] as JsonObject) is { } fallback
            ? Norm.Date(fallback["current_period_end"])
            : null;

        return new ProviderResult
        {
            Id = Id,
            Label = Label,
            Kind = Kind,
            Value = Math.Round(total, 2),
            Unit = Unit,
            Detail = detail,
            Ok = true,
            Plan = plan,
            RenewalAt = periodEnd ?? fallbackRenewal,
            NextResetAt = Norm.Reset(five),
            WeeklyResetAt = Norm.Reset(weekly),
            MonthlyResetAt = periodEnd,
            PrimaryUsagePercent = Percent(five),
            WeeklyUsagePercent = Percent(weekly),
            MonthlyUsagePercent = monthlyPct,
            // Top-level windowLimits.exceeded is present-but-null on the live
            // account, so it is honoured only if a provider sets it true.
            LimitReached = Norm.Bool(windowLimits["exceeded"]) == true || Hit(five) || Hit(weekly),
        };
    }
}

/// <summary>
/// Nous Portal — paid credits via GET {portal}/api/oauth/account. Token: an .env
/// override, then the Hermes agent's auth.json (providers.nous first, then any
/// credential_pool.nous entry).
/// </summary>
public sealed class NousAdapter : IProviderAdapter
{
    public string Id => "nous";
    public string Label => "Nous Portal";
    public ProviderKind Kind => ProviderKind.Balance;
    public string Unit => "USD";
    public IReadOnlyList<string> CredentialHints =>
        ["NOUS_PORTAL_TOKEN", "HERMES_CUSTOM_NOUS_TOKEN"];

    public async Task<ProviderResult> FetchAsync()
    {
        var envToken = EnvStore.Shared.Key(CredentialHints);
        var local = envToken is null ? ModelStore.NousCredential() : null;
        var bearer = envToken ?? local?.Token;
        if (string.IsNullOrWhiteSpace(bearer))
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "no OAuth token");
        }

        var baseUrl = local?.PortalBaseUrl ?? "https://portal.nousresearch.com";
        baseUrl = baseUrl.TrimEnd('/');
        var outcome = await ProviderHttp.CachedAsync("nous", () =>
            ProviderHttp.GetAsync(baseUrl + "/api/oauth/account",
                new Dictionary<string, string> { ["Authorization"] = $"Bearer {bearer}" }));

        if (!outcome.Ok || outcome.Value is not JsonObject data)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }
        if (data["paid_service_access"] is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }

        var paid = Norm.Obj(data["paid_service_access"]);
        var subscription = Norm.Obj(data["subscription"]);
        if (Norm.Number(paid["total_usable_credits"]) is not { } total)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }

        var renewal = Norm.Date(subscription["current_period_end"]);
        var renewalText = renewal is { } r ? Norm.DayOnly(r) : "?";
        var plan = Norm.Plan(subscription["plan"]);
        var detail = $"plan {plan ?? "?"}, renews {renewalText}";

        var granted = Norm.Number(subscription["monthly_credits"]);
        var left = Norm.Number(subscription["credits_remaining"]);
        double? monthlyPct = null;
        if (granted is > 0 && left is { } l)
        {
            monthlyPct = Math.Round(
                Math.Clamp((granted.Value - l) / granted.Value, 0, 1) * 100 * 10,
                MidpointRounding.AwayFromZero) / 10;
        }

        return new ProviderResult
        {
            Id = Id,
            Label = Label,
            Kind = Kind,
            Value = Math.Round(total, 2),
            Unit = Unit,
            Detail = detail,
            Ok = true,
            Plan = plan,
            RenewalAt = renewal,
            MonthlyResetAt = renewal,
            MonthlyUsagePercent = monthlyPct,
        };
    }
}

/// <summary>
/// ILMU (YTL AI Labs) — plan token grant + PAYG wallet (MYR) via the Console API.
/// The console speaks a session cookie, not an API key, so the pasted
/// ilmu_session value is the only usable credential. The MYR wallet is the
/// headline and the subscription detail beneath it.
/// </summary>
public sealed class IlmuAdapter : IProviderAdapter
{
    public string Id => "ilmu";
    public string Label => "ILMU";
    public ProviderKind Kind => ProviderKind.Usage;
    public string Unit => "%";
    public IReadOnlyList<string> CredentialHints =>
        ["HERMES_CUSTOM_ILMU_COOKIE", "ILMU_CONSOLE_COOKIE"];

    private const string BaseUrl = "https://console.ilmu.ai";
    private const string CookieName = "ilmu_session";

    private sealed class Route
    {
        public bool Ok { get; init; }
        public JsonObject? Data { get; init; }
        public string? Error { get; init; }
    }

    private sealed class Sample
    {
        public required Route Subscription { get; init; }
        public required Route Payg { get; init; }
    }

    public async Task<ProviderResult> FetchAsync()
    {
        var cookie = EnvStore.Shared.Key(CredentialHints);
        if (string.IsNullOrWhiteSpace(cookie))
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "no console session cookie");
        }
        var headers = new Dictionary<string, string>
        {
            ["Cookie"] = cookie.Contains('=') ? cookie : $"{CookieName}={cookie}",
            ["Accept"] = "application/json",
        };

        var outcome = await ProviderHttp.CachedAsync("ilmu", async () =>
        {
            async Task<Route> OneAsync(string path)
            {
                try
                {
                    var payload = await ProviderHttp.GetAsync(BaseUrl + path, headers) as JsonObject;
                    return new Route { Ok = true, Data = payload };
                }
                catch (HttpStatusException error) when (error.Status is 401 or 403)
                {
                    return new Route
                    {
                        Ok = false,
                        Error = "console session expired - re-paste the cookie",
                    };
                }
                catch (Exception error)
                {
                    return new Route { Ok = false, Error = ProviderHttp.Safe(error) };
                }
            }

            return new Sample
            {
                Subscription = await OneAsync("/api/subscriptions/current"),
                Payg = await OneAsync("/api/payg/balance"),
            };
        });

        if (!outcome.Ok || outcome.Value is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }
        var sample = outcome.Value;
        if (!sample.Subscription.Ok || sample.Subscription.Data is not { } subData)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, sample.Subscription.Error);
        }

        var data = (subData["data"] as JsonObject)?["data"] as JsonObject ?? new JsonObject();
        var subscriptions = Norm.Objects(data["subscriptions"]).ToList();
        if (subscriptions.Count == 0)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }

        // The active entry is the live grant; a trailing cancelled or expired
        // entry must not mask it. Top-level tokensUsed is dead weight.
        var active = subscriptions.FirstOrDefault(s => Norm.Str(s["status"]) == "active")
                     ?? subscriptions[0];
        var grant = Norm.Number(active["seatTokensGranted"]) ??
                    Norm.Number(active["tokenGrant"]) ??
                    Norm.Number(data["tokenLimit"]);
        var left = Norm.Number(active["tokensRemaining"]) ?? Norm.Number(data["tokenBalance"]);
        var used = Norm.Number(active["tokensUsed"]);

        // Top-up packs extend the same pool; a missing pack field reads as 0.
        if (left is { } l) left = l + (Norm.Number(active["packTokensRemaining"]) ?? 0);
        if (grant is { } g) grant = g + (Norm.Number(active["packTokensGranted"]) ?? 0);
        if (grant is null && left is { } l2 && used is { } u) grant = u + l2;

        var periodEnd = Norm.Date(active["currentPeriodEnd"]) ?? Norm.Date(data["currentPeriodEnd"]);
        var live = periodEnd is { } pe && pe > DateTimeOffset.UtcNow;
        double? pct = null;
        if (Norm.Str(active["status"]) == "active" && live &&
            grant is > 0 && left is { } l3)
        {
            pct = Math.Round(
                Math.Clamp((grant.Value - l3) / grant.Value * 100, 0, 100) * 10,
                MidpointRounding.AwayFromZero) / 10;
        }

        var periodEndIso = periodEnd is { } end ? Norm.DayOnly(end) : null;
        var parts = new List<string>();
        if (grant is { } g2 && left is { } l4)
        {
            parts.Add($"{Tokens(l4)} of {Tokens(g2)} tokens left");
        }
        if (pct is not null)
        {
            if (periodEndIso is not null) parts.Add($"resets {periodEndIso[..10]}");
        }
        else if (Norm.Str(active["status"]) == "active" && periodEndIso is not null && !live)
        {
            parts.Add("plan period ended");
        }

        var autoRenew = active["autoRenew"] ?? data["autoRenew"];
        if (Norm.Truthy(active["cancelledAt"] ?? data["cancelledAt"]) &&
            Norm.Bool(autoRenew) != true)
        {
            parts.Add("plan cancelled (no auto-renew)");
        }

        var plan = Norm.Plan(active["planName"]) ?? Norm.Plan(active["planId"]) ??
                   Norm.Plan(data["planName"]) ?? Norm.Plan(data["planId"]);

        var paygData = (sample.Payg.Data?["data"] as JsonObject)?["data"] as JsonObject;
        var credit = sample.Payg.Ok ? Norm.Number(paygData?["available_myr"]) : null;
        var value = credit ?? pct;
        var headlineUnit = credit is not null ? "MYR" : "%";
        return new ProviderResult
        {
            Id = Id,
            Label = Label,
            Kind = Kind,
            Value = value,
            Unit = headlineUnit,
            Detail = string.Join(" · ", parts),
            Ok = true,
            Plan = plan,
            RenewalAt = periodEnd,
            MonthlyResetAt = periodEnd,
            MonthlyUsagePercent = pct,
            LimitReached = pct is not null && left is <= 0,
        };
    }

    /// <summary>Compact token counts: "?" when absent, M/k units otherwise.</summary>
    private static string Tokens(double value)
    {
        if (value >= 1e6)
        {
            var s = (value / 1e6).ToString("0.0", CultureInfo.InvariantCulture);
            if (s.EndsWith(".0", StringComparison.Ordinal)) s = s[..^2];
            return s + "M";
        }
        if (value >= 1e3) return (value / 1e3).ToString("0", CultureInfo.InvariantCulture) + "k";
        return value.ToString("0", CultureInfo.InvariantCulture);
    }
}
