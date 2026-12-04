using System.Collections.ObjectModel;
using System.Windows.Media;
using AICreditPulse.Core;
using AICreditPulse.Core.Models;

namespace AICreditPulse.App.ViewModels;

public sealed class UsageWindowViewModel
{
    public required string Label { get; init; }
    public required double Percent { get; init; }
    public required string Caption { get; init; }
    public required Brush BarBrush { get; init; }
}

/// <summary>
/// Shared status presentation used by builtin and custom provider rows, so both
/// surfaces apply the exact same thresholds as the macOS build.
/// </summary>
public static class ProviderPresentation
{
    public static readonly Brush Green = Frozen("#2EA043");
    public static readonly Brush Amber = Frozen("#F5A524");
    public static readonly Brush Red = Frozen("#DA3633");
    public static readonly Brush Grey = Frozen("#8A8A8A");
    public static readonly Brush Accent = Frozen("#0067C0");
    public static readonly Brush SecondaryText = Frozen("#6B6B6B");

    private static Brush Frozen(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    public static string Headline(ProviderResult? provider)
    {
        if (provider is null || !provider.Ok) return "—";
        if (provider.Kind == ProviderKind.Balance)
        {
            if (provider.Value is null && !provider.Unlimited) return "—";
            if (provider.Value is { } value)
            {
                var prefix = UnitPrefix(provider.Unit);
                return prefix.Length > 0
                    ? $"{prefix} {value:0.00}"
                    : $"{value:0.00} {provider.Unit}";
            }
            return "no cap";
        }
        if (provider.Value is not { } amount) return "—";
        // ILMU's wallet is a MYR amount even though the row kind is "usage"
        // (the subscription window rides along). Printing it as a percentage
        // would be false, so honour its published unit.
        if (string.Equals(provider.Unit, "MYR", StringComparison.OrdinalIgnoreCase))
        {
            return $"RM {amount:0.00}";
        }
        return $"{amount:0.0}%";
    }

    public static string UnitPrefix(string unit) => unit.ToUpperInvariant() switch
    {
        "USD" => "$",
        "MYR" => "RM",
        "CNY" => "¥",
        _ => "",
    };

    public static Brush DotBrush(ProviderResult? provider)
    {
        if (provider is null) return Grey;
        if (!provider.Ok) return provider.IsUnconfigured ? Grey : Red;
        if (provider.LimitReached) return Red;
        if (provider.Kind == ProviderKind.Balance && provider.Value is <= 0 && !provider.Unlimited)
        {
            return PlanFlags.IsFreeOrTrial(provider.Plan) ? Grey : Red;
        }
        var windows = new[]
        {
            provider.EffectivePrimaryUsagePercent,
            provider.EffectiveWeeklyUsagePercent,
            provider.EffectiveMonthlyUsagePercent,
        }.Where(v => v is not null).Select(v => v!.Value).ToList();
        if (windows.Count == 0) return Green;
        var maxUsed = windows.Max();
        if (maxUsed >= 90) return Red;
        if (maxUsed >= 60) return Amber;
        return Green;
    }

    public static Brush BarBrush(double percentWritten)
    {
        if (percentWritten >= 90) return Red;
        if (percentWritten >= 60) return Amber;
        return Accent;
    }

    public static void FillWindows(ProviderResult? provider, ObservableCollection<UsageWindowViewModel> windows)
    {
        windows.Clear();
        if (provider is null || !provider.Ok) return;
        if (provider.PrimaryUsagePercent is { } primary)
        {
            windows.Add(Window("5h", primary, provider));
        }
        if (provider.WeeklyUsagePercent is { } weekly)
        {
            windows.Add(Window("wk", weekly, provider));
        }
        if (provider.MonthlyUsagePercent is { } monthly)
        {
            windows.Add(Window("mo", monthly, provider));
        }
    }

    private static UsageWindowViewModel Window(string label, double pct, ProviderResult provider)
    {
        var barPercent = provider.BarPercent(pct);
        return new UsageWindowViewModel
        {
            Label = label,
            Percent = Math.Clamp(barPercent, 0, 100),
            Caption = provider.WindowCaption(pct),
            BarBrush = BarBrush(barPercent),
        };
    }

    public static string TotalText(double usd, double credits)
    {
        var parts = new List<string>();
        if (usd != 0 || credits == 0) parts.Add($"${usd:0.00}");
        if (credits != 0) parts.Add($"{credits:0.00} credits");
        return parts.Count == 0 ? "—" : string.Join(" · ", parts);
    }
}
