using System.Text.Json.Nodes;
using AICreditPulse.Core.Http;
using AICreditPulse.Core.Models;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.Core.Providers;

/// <summary>
/// Z.ai / GLM — coding-plan quota windows, or a probed PAYG funding state when
/// no Coding Plan is attached. An absent plan is code 500 in an otherwise
/// successful HTTP response; a 1-token chat then classifies the wallet.
/// </summary>
public sealed class ZaiAdapter : IProviderAdapter
{
    public string Id => "zai";
    public string Label => "Z.ai / GLM";
    public ProviderKind Kind => ProviderKind.Balance;
    public string Unit => "USD";
    public IReadOnlyList<string> CredentialHints => ["GLM_API_KEY", "ZAI_API_KEY", "ZHIPU_API_KEY"];

    private const string NoPlan = "No coding plan (PAYG only)";
    private static readonly TimeSpan ProbeTtl = TimeSpan.FromMinutes(15);

    private sealed class Sample
    {
        public required string Key { get; init; }
        public string? Error { get; init; }
        public JsonObject? Data { get; init; }
    }

    private sealed class ProbeSample
    {
        public JsonObject? Payload { get; init; }
        public string? HttpError { get; init; }
    }

    public async Task<ProviderResult> FetchAsync()
    {
        var collected = EnvStore.Shared.KeyCandidates(CredentialHints).ToList();
        foreach (var key in ModelStore.ZaiKeys())
        {
            if (!collected.Contains(key)) collected.Add(key);
        }
        if (collected.Count == 0)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "no API key");
        }
        var keys = collected.ToArray();

        var quotaOutcome = await ProviderHttp.CachedAsync("zai:quota", async () =>
        {
            var last = new Sample { Key = keys[0], Error = "provider data unavailable" };
            foreach (var key in keys)
            {
                try
                {
                    var payload = await ProviderHttp.GetAsync(
                        "https://api.z.ai/api/monitor/usage/quota/limit",
                        new Dictionary<string, string> { ["Authorization"] = $"Bearer {key}" });
                    return new Sample { Key = key, Data = payload as JsonObject };
                }
                catch (HttpStatusException error) when (error.Status is 401 or 403)
                {
                    last = new Sample { Key = key, Error = ProviderHttp.Safe(error) };
                }
                catch (Exception error)
                {
                    last = new Sample { Key = key, Error = ProviderHttp.Safe(error) };
                    break;
                }
            }
            return last;
        });

        if (!quotaOutcome.Ok || quotaOutcome.Value is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }
        var quota = quotaOutcome.Value;
        if (quota.Data is not { } quotaData)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, quota.Error);
        }

        var headers = new Dictionary<string, string> { ["Authorization"] = $"Bearer {quota.Key}" };
        var noPlan = Norm.Number(quotaData["code"]) == 500 &&
                     Norm.Bool(quotaData["success"]) == false &&
                     (Norm.Str(quotaData["msg"]) ?? "").ToLowerInvariant().Contains("coding plan");
        if (noPlan) return await PaygProbeAsync(headers, quota.Key);

        if (Norm.Number(quotaData["code"]) != 200 ||
            Norm.Bool(quotaData["success"]) != true ||
            quotaData["data"] is not JsonObject data ||
            data["limits"] is not JsonArray limits)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }

        // Z.ai renamed the plan windows' type to CREDIT_LIMIT; TOKENS_LIMIT is the
        // older spelling. A unit reported under both is ambiguous and is dropped.
        var byUnit = new Dictionary<double, JsonObject>();
        var conflicted = new HashSet<double>();
        foreach (var limit in limits.OfType<JsonObject>())
        {
            var type = Norm.Str(limit["type"]);
            if (type is not ("TOKENS_LIMIT" or "CREDIT_LIMIT")) continue;
            if (Norm.Number(limit["unit"]) is not { } unit) continue;
            if (byUnit.ContainsKey(unit)) conflicted.Add(unit);
            else byUnit[unit] = limit;
        }
        foreach (var unit in conflicted) byUnit.Remove(unit);

        byUnit.TryGetValue(3, out var five);
        byUnit.TryGetValue(6, out var weekly);
        if (five is null && weekly is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }

        return new ProviderResult
        {
            Id = Id,
            Label = Label,
            Kind = Kind,
            Value = null,
            Unit = Unit,
            Detail = "GLM Coding Plan quota",
            Ok = true,
            Plan = "GLM Coding Plan",
            NextResetAt = Norm.Date(five?["nextResetTime"]),
            WeeklyResetAt = Norm.Date(weekly?["nextResetTime"]),
            PrimaryUsagePercent = Norm.Number(five?["percentage"]),
            WeeklyUsagePercent = Norm.Number(weekly?["percentage"]),
        };
    }

    /// <summary>1-token chat probe: code 1113 / "insufficient balance" means depleted.</summary>
    private async Task<ProviderResult> PaygProbeAsync(Dictionary<string, string> headers, string key)
    {
        // The probe is a billable chat call. Its cache entry is keyed by a hash
        // of the credential (a rotated key misses it naturally) and is sticky:
        // a manual "Refresh now" does not buy another probe inside the TTL.
        var keyTag = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..12];
        var outcome = await ProviderHttp.CachedAsync($"zai:probe:{keyTag}", async () =>
        {
            try
            {
                var body = new JsonObject
                {
                    ["model"] = "glm-5.3-flash",
                    ["messages"] = new JsonArray(new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = "hi",
                    }),
                    ["max_tokens"] = 1,
                };
                var (status, json) = await ProviderHttp.PostRawAsync(
                    "https://api.z.ai/api/paas/v4/chat/completions", headers, body);
                var payload = json as JsonObject ?? new JsonObject();
                if (status is >= 200 and < 300)
                {
                    return new ProbeSample { Payload = payload };
                }
                return new ProbeSample
                {
                    Payload = payload,
                    HttpError = $"provider request failed (HTTP {status})",
                };
            }
            catch (Exception error)
            {
                return new ProbeSample { HttpError = ProviderHttp.Safe(error) };
            }
        }, ProbeTtl, sticky: true);

        if (!outcome.Ok || outcome.Value is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }
        var probe = outcome.Value;
        var payload = probe.Payload ?? new JsonObject();
        var errorDict = Norm.Obj(payload["error"]);
        var codes = new[] { Norm.Number(payload["code"]), Norm.Number(errorDict["code"]) }
            .Where(v => v is not null).Select(v => v!.Value).ToList();
        var messages = new[]
            {
                Norm.Str(payload["msg"]),
                Norm.Str(payload["message"]),
                Norm.Str(errorDict["message"]),
            }
            .Where(m => m is not null).Select(m => m!).ToList();

        if (codes.Contains(1113) ||
            messages.Any(m => m.ToLowerInvariant().Contains("insufficient balance")))
        {
            return new ProviderResult
            {
                Id = Id,
                Label = Label,
                Kind = Kind,
                Value = 0,
                Unit = Unit,
                Detail = "PAYG balance empty",
                Ok = true,
                Plan = NoPlan,
            };
        }

        if (probe.HttpError is not null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, probe.HttpError);
        }

        var completed = payload["choices"] is JsonArray { Count: > 0 } ||
                        !string.IsNullOrWhiteSpace(Norm.Str(payload["id"]));
        if (!completed)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }
        return new ProviderResult
        {
            Id = Id,
            Label = Label,
            Kind = Kind,
            Value = null,
            Unit = Unit,
            Detail = "Funded (PAYG) - balance not exposed by API",
            Ok = true,
            Plan = NoPlan,
        };
    }
}

/// <summary>
/// OpenCode — rolling/weekly/monthly windows via opencode.ai/zen/go/v1/usage.
/// Keys from .env first, then the local OpenCode login (v2 SQLite credential
/// store, v1 auth.json). A 401/403 refuses that credential, not the account.
/// </summary>
public sealed class OpenCodeAdapter : IProviderAdapter
{
    public string Id => "opencode";
    public string Label => "OpenCode";
    public ProviderKind Kind => ProviderKind.Usage;
    public string Unit => "%";
    public IReadOnlyList<string> CredentialHints =>
        ["OPENCODE_API_KEY", "OPENCODE_ZEN_API_KEY", "OPENCODE_GO_API_KEY"];

    private sealed class Sample
    {
        public bool Ok { get; init; }
        public string? Error { get; init; }
        public JsonObject? Data { get; init; }
        public string? Plan { get; init; }
        public DateTimeOffset? RenewalAt { get; init; }
    }

    /// <summary>The Go tier is not in the usage payload; the Console's /api/go/status has it.</summary>
    private static async Task<(string? Plan, DateTimeOffset? RenewalAt)> GoStatusAsync(
        string token, string? server)
    {
        var origin = string.IsNullOrWhiteSpace(server)
            ? "https://opencode.ai/console"
            : server.Trim();
        if (origin.StartsWith("https://console.opencode.ai", StringComparison.Ordinal))
        {
            origin = "https://opencode.ai/console" + origin["https://console.opencode.ai".Length..];
        }
        origin = origin.TrimEnd('/');
        if (!origin.StartsWith("https://", StringComparison.Ordinal) ||
            !Uri.TryCreate(origin + "/api/go/status", UriKind.Absolute, out var url))
        {
            return (null, null);
        }

        try
        {
            var payload = await ProviderHttp.GetAsync(url.ToString(),
                new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" }) as JsonObject;
            if (payload is null) return (null, null);
            var access = payload["access"] as JsonObject;
            return (PlanLabel(payload["product"]), Norm.Date(access?["endsAt"]));
        }
        catch (Exception)
        {
            return (null, null);
        }
    }

    private static string? PlanLabel(JsonNode? raw)
    {
        var plan = Norm.Plan(raw);
        return plan switch
        {
            null => null,
            "go" => "Go",
            "go-plus" => "Go Plus",
            "go-teams" => "Go Teams",
            _ => plan,
        };
    }

    public async Task<ProviderResult> FetchAsync()
    {
        var collected = EnvStore.Shared.KeyCandidates(CredentialHints).ToList();
        var local = ModelStore.OpenCodeCredentials();
        foreach (var token in local.Tokens)
        {
            if (!collected.Contains(token)) collected.Add(token);
        }
        var keys = collected.ToArray();
        var servers = local.Servers;

        if (keys.Length == 0)
        {
            var error = local.LoginExpired
                ? "OpenCode login expired — run `opencode auth login`"
                : "no API key";
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, error);
        }

        var outcome = await ProviderHttp.CachedAsync("opencode", async () =>
        {
            var lastError = "provider data unavailable";
            var refusedAll = false;
            foreach (var key in keys)
            {
                try
                {
                    var payload = await ProviderHttp.GetAsync(
                        "https://opencode.ai/zen/go/v1/usage",
                        new Dictionary<string, string> { ["Authorization"] = $"Bearer {key}" }) as JsonObject;
                    var status = await GoStatusAsync(key, servers.GetValueOrDefault(key));
                    return new Sample
                    {
                        Ok = true,
                        Data = payload,
                        Plan = status.Plan,
                        RenewalAt = status.RenewalAt,
                    };
                }
                catch (HttpStatusException error) when (error.Status is 401 or 403)
                {
                    lastError = ProviderHttp.Safe(error);
                    refusedAll = true;
                }
                catch (Exception error)
                {
                    lastError = ProviderHttp.Safe(error);
                    refusedAll = false;
                    break;
                }
            }
            if (refusedAll)
            {
                lastError = "OpenCode credential refused or expired — run `opencode auth login`, or create a key in OpenCode Console";
            }
            return new Sample { Ok = false, Error = lastError };
        });

        if (!outcome.Ok || outcome.Value is null)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }
        var sample = outcome.Value;
        if (!sample.Ok)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, sample.Error);
        }
        if (sample.Data?["usage"] is not JsonObject usage)
        {
            return ProviderResult.Unavailable(Id, Label, Kind, Unit, "provider data unavailable");
        }

        var rolling = Norm.Obj(usage["rolling"]);
        var weekly = Norm.Obj(usage["weekly"]);
        var monthly = Norm.Obj(usage["monthly"]);
        var weeklyPct = Norm.Number(weekly["percent"]);
        var monthlyPct = Norm.Number(monthly["percent"]);
        var pct = Norm.Number(rolling["percent"]);

        var detail = $"5h {Norm.Text(pct)}%, weekly {Norm.Text(weeklyPct)}%";
        if (Norm.Str(monthly["status"]) == "rate-limited")
        {
            detail += $" (monthly {Norm.Text(monthlyPct)}% — limited)";
        }

        var subscription = Norm.Obj(sample.Data["subscription"]);
        var windows = new[] { rolling, weekly, monthly };
        return new ProviderResult
        {
            Id = Id,
            Label = Label,
            Kind = Kind,
            Value = pct,
            Unit = Unit,
            Detail = detail,
            Ok = true,
            Plan = sample.Plan ?? Norm.Plan(sample.Data["plan"]) ?? Norm.Plan(subscription["plan"]),
            RenewalAt = sample.RenewalAt ?? Norm.Date(subscription["current_period_end"]),
            NextResetAt = Norm.Reset(rolling),
            WeeklyResetAt = Norm.Reset(weekly),
            MonthlyResetAt = Norm.Reset(monthly),
            PrimaryUsagePercent = pct,
            WeeklyUsagePercent = weeklyPct,
            MonthlyUsagePercent = monthlyPct,
            LimitReached = windows.Any(w => Norm.Str(w["status"]) == "rate-limited"),
        };
    }
}
