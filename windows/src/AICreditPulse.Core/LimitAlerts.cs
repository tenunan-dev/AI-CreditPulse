using AICreditPulse.Core.Models;

namespace AICreditPulse.Core;

public sealed record LimitAlert(string ProviderId, string Label, string Message);

/// <summary>
/// Decides when a provider turning red deserves a notification: a limit reached,
/// a paid wallet depleted, or a window at 90% or more. Failed fetches never
/// alert. Each condition fires at most once per reset window; with no known
/// reset time it fires again only after the row has recovered.
/// </summary>
public static class LimitAlerts
{
    public const double Threshold = 90;

    private sealed record Condition(string Kind, string Message, DateTimeOffset? Reset);

    /// <param name="visibleRows">Only rows the user shows; hidden rows never alert.</param>
    /// <param name="state">"provider|condition" → the reset instant it is muted
    /// until (null = until recovery). Updated in place; persist it across runs.</param>
    public static IReadOnlyList<LimitAlert> Evaluate(
        IEnumerable<ProviderResult> visibleRows,
        IDictionary<string, DateTimeOffset?> state,
        DateTimeOffset now)
    {
        var alerts = new List<LimitAlert>();
        foreach (var row in visibleRows)
        {
            // A failed or unconfigured pull says nothing about the quota: keep state.
            if (!row.Ok) continue;
            var conditions = Conditions(row).ToList();

            // Recovered conditions re-arm, unless their window is still running
            // (a percentage hovering around 90 must not nag).
            var prefix = row.Id + "|";
            foreach (var key in state.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
            {
                if (conditions.Any(c => prefix + c.Kind == key)) continue;
                if (state[key] is not { } until || now >= until) state.Remove(key);
            }

            var fresh = new List<string>();
            foreach (var condition in conditions)
            {
                var key = prefix + condition.Kind;
                if (state.TryGetValue(key, out var until) && (until is null || now < until)) continue;
                state[key] = condition.Reset is { } reset && reset > now ? reset : null;
                fresh.Add(condition.Message);
            }
            if (fresh.Count > 0)
            {
                alerts.Add(new LimitAlert(row.Id, row.Label, string.Join(", ", fresh)));
            }
        }
        return alerts;
    }

    private static IEnumerable<Condition> Conditions(ProviderResult row)
    {
        var any = false;
        foreach (var (kind, name, used, reset) in new[]
                 {
                     ("5h", "5-hour window", row.EffectivePrimaryUsagePercent, row.NextResetAt),
                     ("wk", "weekly window", row.EffectiveWeeklyUsagePercent, row.WeeklyResetAt),
                     ("mo", "monthly window", row.EffectiveMonthlyUsagePercent, row.MonthlyResetAt),
                 })
        {
            if (used is not { } percent || percent < Threshold) continue;
            any = true;
            yield return new Condition(kind, $"{name} {percent:0}% used", reset);
        }
        if (row.LimitReached && !any)
        {
            yield return new Condition("limit", "limit reached", row.NextResetAt ?? row.MonthlyResetAt);
        }
        if (row.Kind == ProviderKind.Balance && row.Value is <= 0 && !row.Unlimited &&
            !PlanFlags.IsFreeOrTrial(row.Plan))
        {
            yield return new Condition("balance", "balance depleted", null);
        }
    }
}
