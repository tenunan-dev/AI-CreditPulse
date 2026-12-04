namespace AICreditPulse.Core.Models;

/// <summary>
/// Normalized provider result — the C# port of the Swift/Hermes <c>_result()</c>
/// contract. One shape for every provider so the tray flyout and the main window
/// never need per-provider special cases.
/// </summary>
public sealed class ProviderResult
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required ProviderKind Kind { get; init; }

    /// <summary>Headline: remaining balance for <see cref="ProviderKind.Balance"/>,
    /// percent used for <see cref="ProviderKind.Usage"/>.</summary>
    public double? Value { get; init; }
    public required string Unit { get; init; }
    public string Detail { get; init; } = "";
    public bool Ok { get; init; }
    /// <summary>Safe, authored error vocabulary only — never provider response text.</summary>
    public string? Error { get; init; }
    public DateTimeOffset Ts { get; init; } = DateTimeOffset.Now;

    public string? Plan { get; init; }
    public DateTimeOffset? RenewalAt { get; init; }
    public DateTimeOffset? NextResetAt { get; init; }
    public DateTimeOffset? WeeklyResetAt { get; init; }
    public DateTimeOffset? MonthlyResetAt { get; init; }

    public double? PrimaryUsagePercent { get; init; }
    public double? WeeklyUsagePercent { get; init; }
    public double? MonthlyUsagePercent { get; init; }

    /// <summary>What the window percentages mean: % used (default) or % left.</summary>
    public UsageSemantics UsageSemantics { get; init; } = UsageSemantics.Used;

    public bool LimitReached { get; init; }
    /// <summary>Provider answered and reports no ceiling at all (OpenRouter with no per-key limit).</summary>
    public bool Unlimited { get; init; }

    /// <summary>The numeric percent the bar should fill, after semantics are applied.</summary>
    public double BarPercent(double pct) =>
        UsageSemantics == UsageSemantics.Left ? 100.0 - pct : pct;

    /// <summary>Unambiguous caption, e.g. "43% used" / "43% left".</summary>
    public string WindowCaption(double pct) =>
        $"{pct:0}% {(UsageSemantics == UsageSemantics.Left ? "left" : "used")}";

    public double? EffectivePrimaryUsagePercent =>
        PrimaryUsagePercent is { } p ? BarPercent(p) : null;
    public double? EffectiveWeeklyUsagePercent =>
        WeeklyUsagePercent is { } p ? BarPercent(p) : null;
    public double? EffectiveMonthlyUsagePercent =>
        MonthlyUsagePercent is { } p ? BarPercent(p) : null;

    /// <summary>True when the row is missing a usable credential rather than reporting a live failure.</summary>
    public bool IsUnconfigured => Error switch
    {
        "no API key" or
        "no OAuth token" or
        "no access token" or
        "no apiKey in auth.json" or
        "no ~/.codex/auth.json" or
        "no ~/.commandcode/auth.json" or
        "no console session cookie" or
        "console session expired - re-paste the cookie" or
        "token expired — run `claude` once to refresh" or
        "OpenCode login expired — run `opencode auth login`" or
        "OpenCode credential refused or expired — run `opencode auth login`, or create a key in OpenCode Console" or
        "no Command Code login — run `commandcode login`" => true,
        _ => false,
    };

    /// <summary>Error rows always pass through the central safe-vocabulary voucher.</summary>
    public static ProviderResult Unavailable(
        string id, string label, ProviderKind kind, string unit,
        string? error = null, string? plan = null) =>
        new()
        {
            Id = id,
            Label = label,
            Kind = kind,
            Unit = unit,
            Ok = false,
            Error = error is null ? null : Http.ProviderHttp.Sanitized(error),
            Plan = plan,
        };
}

public enum ProviderKind
{
    Balance,
    Usage,
}

public enum UsageSemantics
{
    Used,
    Left,
}
