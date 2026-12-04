using System.Text.Json.Nodes;
using AICreditPulse.Core.Http;
using AICreditPulse.Core.Models;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.Core.Providers;

/// <summary>
/// Claude subscription usage via GET api.anthropic.com/api/oauth/usage.
/// Credential order: CLAUDE_CODE_OAUTH_TOKEN in .env, then Claude Code's own
/// store (file first, then Windows Credential Manager). Token expiry is never
/// judged pre-emptively: the API's 401 is authoritative.
/// </summary>
public sealed class ClaudeAdapter : IProviderAdapter
{
    public string Id => "claude";
    public string Label => "Claude";
    public ProviderKind Kind => ProviderKind.Usage;
    public string Unit => "%";
    public IReadOnlyList<string> CredentialHints => ["CLAUDE_CODE_OAUTH_TOKEN"];

    private sealed class Sample
    {
        public bool Ok { get; init; }
        public string? Error { get; init; }
        public string? Plan { get; init; }
        public JsonObject? Data { get; init; }
    }

    public async Task<ProviderResult> FetchAsync()
    {
        var overrideToken = EnvStore.Shared.Key("CLAUDE_CODE_OAUTH_TOKEN");
        var outcome = await ProviderHttp.CachedAsync("claude", async () =>
        {
            var token = overrideToken;
            string? plan = null;
            if (token is null && ModelStore.ClaudeCredentials() is { } credentials)
            {
                token = credentials.Token;
                plan = credentials.Plan;
            }
            if (string.IsNullOrEmpty(token))
            {
                return new Sample { Ok = false, Error = "no OAuth token" };
            }

            try
            {
                var payload = await ProviderHttp.GetAsync(
                    "https://api.anthropic.com/api/oauth/usage",
                    new Dictionary<string, string>
                    {
                        ["Authorization"] = $"Bearer {token}",
                        ["anthropic-beta"] = "oauth-2025-04-20",
                    });
                return new Sample { Ok = true, Plan = plan, Data = payload as JsonObject };
            }
            catch (HttpStatusException error) when (error.Status == 401)
            {
                return new Sample
                {
                    Ok = false,
                    Error = "token expired — run `claude` once to refresh",
                    Plan = plan,
                };
            }
            catch (Exception error)
            {
                return new Sample { Ok = false, Error = ProviderHttp.Safe(error), Plan = plan };
            }
        });

        if (!outcome.Ok || outcome.Value is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }
        var sample = outcome.Value;
        if (!sample.Ok)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, sample.Error, sample.Plan);
        }
        if (sample.Data is not { } data ||
            (data["five_hour"] is null && data["seven_day"] is null))
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit,
                "provider data unavailable", sample.Plan);
        }

        var five = Norm.Obj(data["five_hour"]);
        var week = Norm.Obj(data["seven_day"]);
        var utilization = Norm.Number(five["utilization"]);
        var weeklyUtilization = Norm.Number(week["utilization"]);
        var pct = utilization is { } u ? Math.Round(u * 10, MidpointRounding.AwayFromZero) / 10 : (double?)null;
        var weeklyPct = weeklyUtilization is { } w
            ? Math.Round(w * 10, MidpointRounding.AwayFromZero) / 10
            : (double?)null;

        var detail = $"5h {Norm.Text(utilization)}%";
        if (data["seven_day"] is not null) detail += $", weekly {Norm.Text(weeklyUtilization)}%";

        var subscription = Norm.Obj(data["subscription"]);
        var planText = Norm.Str(data["plan_type"]) ?? Norm.Str(data["plan"]) ??
                       Norm.Str(subscription["plan"]) ?? sample.Plan;
        return new ProviderResult
        {
            Id = Id,
            Label = Label,
            Kind = Kind,
            Value = pct,
            Unit = Unit,
            Detail = detail,
            Ok = true,
            Plan = planText,
            RenewalAt = Norm.Date(subscription["current_period_end"]),
            NextResetAt = Norm.Reset(five),
            WeeklyResetAt = Norm.Reset(week),
            PrimaryUsagePercent = pct,
            WeeklyUsagePercent = weeklyPct,
        };
    }
}

/// <summary>
/// Codex — ChatGPT subscription usage via chatgpt.com/backend-api/wham/usage,
/// credentials from %USERPROFILE%\.codex\auth.json.
/// </summary>
public sealed class CodexAdapter : IProviderAdapter
{
    public string Id => "codex";
    public string Label => "Codex";
    public ProviderKind Kind => ProviderKind.Usage;
    public string Unit => "%";
    public IReadOnlyList<string> CredentialHints => [];

    public async Task<ProviderResult> FetchAsync()
    {
        var auth = ModelStore.ReadJson(Path.Combine(ModelStore.CodexHome, "auth.json"));
        if (auth is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "no ~/.codex/auth.json");
        }
        var tokens = Norm.Obj(auth["tokens"]);
        var token = Norm.Str(tokens["access_token"]) ?? "";
        if (token.Length == 0)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "no access token");
        }

        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {token}",
            ["chatgpt-account-id"] = Norm.Str(tokens["account_id"]) ?? "",
        };

        try
        {
            var payload = await ProviderHttp.GetAsync(
                "https://chatgpt.com/backend-api/wham/usage", headers) as JsonObject;
            if (payload?["rate_limit"] is not JsonObject rateLimit)
            {
                return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
            }

            var five = Norm.Obj(rateLimit["primary_window"]);
            var week = Norm.Obj(rateLimit["secondary_window"]);
            var pct = Norm.Number(five["used_percent"]);
            var weeklyPct = Norm.Number(week["used_percent"]);
            var plan = Norm.Plan(payload["plan_type"]);
            var detail = $"5h {Norm.Text(five["used_percent"])}%, weekly {Norm.Text(week["used_percent"])}%, plan {plan ?? "?"}";
            var subscription = Norm.Obj(payload["subscription"]);
            var observedAt = ProviderHttp.ObservedAt("codex") ?? DateTimeOffset.UtcNow;
            return new ProviderResult
            {
                Id = Id,
                Label = Label,
                Kind = Kind,
                Value = pct,
                Unit = Unit,
                Detail = detail,
                Ok = true,
                Plan = plan,
                RenewalAt = Norm.Date(subscription["current_period_end"]),
                NextResetAt = Norm.Reset(five, observedAt),
                WeeklyResetAt = Norm.Reset(week, observedAt),
                PrimaryUsagePercent = pct,
                WeeklyUsagePercent = weeklyPct,
                LimitReached = Norm.Bool(rateLimit["limit_reached"]) == true,
            };
        }
        catch (Exception error)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, ProviderHttp.Safe(error));
        }
    }
}
