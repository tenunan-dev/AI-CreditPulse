using AICreditPulse.Core.Models;
using AICreditPulse.Core.Providers;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.Core;

public interface IProviderAdapter
{
    string Id { get; }
    string Label { get; }
    ProviderKind Kind { get; }
    string Unit { get; }
    /// <summary>.env key names used by this provider, for the Settings UI.</summary>
    IReadOnlyList<string> CredentialHints { get; }
    Task<ProviderResult> FetchAsync();
}

public enum MenubarStatus
{
    Green,
    Grey,
    Amber,
    Red,
}

/// <summary>
/// Registry + combined refresh. Providers fetch concurrently; a failed adapter
/// keeps its own identity in the summary rather than failing the whole pull.
/// </summary>
public static class ProviderRegistry
{
    /// <summary>Builtins first, then the user's custom URL-key providers. Recomputed
    /// so a freshly saved custom provider appears without an app restart.</summary>
    public static IReadOnlyList<IProviderAdapter> Adapters
    {
        get
        {
            var adapters = new List<IProviderAdapter>(Builtin);
            adapters.AddRange(CustomProviderStore.Load().Select(c => new CustomProviderAdapter(c)));
            return adapters;
        }
    }

    public static readonly IReadOnlyList<IProviderAdapter> Builtin =
    [
        new NousAdapter(),
        new CodexAdapter(),
        new ClaudeAdapter(),
        new ZaiAdapter(),
        new OpenCodeAdapter(),
        new CommandCodeAdapter(),
        new DeepSeekAdapter(),
        new OpenRouterAdapter(),
        new IlmuAdapter(),
    ];

    public static IProviderAdapter? Adapter(string id) =>
        Adapters.FirstOrDefault(a => a.Id == id);

    public sealed class Snapshot
    {
        public required IReadOnlyList<ProviderResult> Providers { get; init; }
        public required double CombinedBalanceUsd { get; init; }
        public required double CombinedBalanceCredits { get; init; }
        public required DateTimeOffset Ts { get; init; }

        public MenubarStatus Status => MenubarStatusMath.Worst(Providers);
    }

    /// <summary>User "Refresh now": drops cached answers but keeps billable probes
    /// inside their own TTL.</summary>
    public static void ClearCaches() => Http.ProviderHttp.ClearCache();

    /// <summary>The cache-key prefix an adapter stores its routes under.</summary>
    public static string CacheKeyPrefix(IProviderAdapter adapter) =>
        adapter is CustomProviderAdapter ? $"custom-{adapter.Id}" : adapter.Id;

    /// <summary>
    /// A credential changed in .env: forget exactly the providers that read one
    /// of those names (sticky probe entries included, since they belonged to
    /// the old key). Returns the affected provider ids.
    /// </summary>
    public static IReadOnlyList<string> InvalidateForEnvNames(IEnumerable<string> names)
    {
        var changed = names.ToHashSet(StringComparer.Ordinal);
        var affected = new List<string>();
        foreach (var adapter in Adapters)
        {
            if (!adapter.CredentialHints.Any(changed.Contains)) continue;
            Http.ProviderHttp.Invalidate(CacheKeyPrefix(adapter));
            affected.Add(adapter.Id);
        }
        return affected;
    }

    public static async Task<Snapshot> SnapshotAsync()
    {
        var adapters = Adapters;
        var tasks = adapters.Select(async (adapter, index) =>
        {
            ProviderResult result;
            try
            {
                result = await adapter.FetchAsync();
            }
            catch (Exception)
            {
                result = ProviderResult.Unavailable(
                    adapter.Id, adapter.Label, adapter.Kind, adapter.Unit,
                    "provider data unavailable");
            }
            return (index, result);
        }).ToArray();
        var results = await Task.WhenAll(tasks);
        var ordered = results.OrderBy(r => r.index).Select(r => r.result).ToList();

        var usd = ordered
            .Where(p => p.Kind == ProviderKind.Balance && p.Ok && p.Value is not null &&
                        string.Equals(p.Unit, "USD", StringComparison.OrdinalIgnoreCase))
            .Sum(p => p.Value ?? 0);
        var credits = ordered
            .Where(p => p.Kind == ProviderKind.Balance && p.Ok && p.Value is not null &&
                        string.Equals(p.Unit, "CREDITS", StringComparison.OrdinalIgnoreCase))
            .Sum(p => p.Value ?? 0);

        return new Snapshot
        {
            Providers = ordered,
            CombinedBalanceUsd = Math.Round(usd, 2),
            CombinedBalanceCredits = Math.Round(credits, 2),
            Ts = DateTimeOffset.Now,
        };
    }
}

/// <summary>The gauge thresholds, factored out so tests and both surfaces agree.</summary>
public static class MenubarStatusMath
{
    public static MenubarStatus Worst(IEnumerable<ProviderResult> rows)
    {
        var worst = MenubarStatus.Green;
        foreach (var p in rows)
        {
            if (!p.Ok)
            {
                worst = Promote(worst, p.IsUnconfigured ? MenubarStatus.Grey : MenubarStatus.Red);
                continue;
            }
            if (p.LimitReached)
            {
                worst = Promote(worst, MenubarStatus.Red);
                continue;
            }
            if (p.Kind == ProviderKind.Balance && p.Value is <= 0 && !p.Unlimited &&
                !PlanFlags.IsFreeOrTrial(p.Plan))
            {
                worst = Promote(worst, MenubarStatus.Red);
            }

            var windows = new[]
            {
                p.EffectivePrimaryUsagePercent,
                p.EffectiveWeeklyUsagePercent,
                p.EffectiveMonthlyUsagePercent,
            }.Where(v => v is not null).Select(v => v!.Value).ToList();
            if (windows.Count == 0) continue;
            var maxUsed = windows.Max();
            if (maxUsed >= 90) worst = Promote(worst, MenubarStatus.Red);
            else if (maxUsed >= 60) worst = Promote(worst, MenubarStatus.Amber);
        }
        return worst;
    }

    private static int Rank(MenubarStatus status) => status switch
    {
        MenubarStatus.Green => 0,
        MenubarStatus.Grey => 1,
        MenubarStatus.Amber => 2,
        MenubarStatus.Red => 3,
        _ => 0,
    };

    /// <summary>Monotonic upgrade — grey (idle) can never drown out a real alarm.</summary>
    private static MenubarStatus Promote(MenubarStatus current, MenubarStatus other) =>
        Rank(other) > Rank(current) ? other : current;

    public static string Color(MenubarStatus status) => status switch
    {
        MenubarStatus.Green => "green",
        MenubarStatus.Amber => "amber",
        MenubarStatus.Red => "red",
        _ => "grey",
    };
}

public static class PlanFlags
{
    /// <summary>A plan explicitly free/trial/none is not a fault when credit is 0;
    /// a missing plan counts as paid.</summary>
    public static bool IsFreeOrTrial(string? plan)
    {
        if (string.IsNullOrWhiteSpace(plan)) return false;
        var p = plan.ToLowerInvariant();
        return p.Contains("free") || p.Contains("trial") || p == "none";
    }
}
