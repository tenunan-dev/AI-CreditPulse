using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AICreditPulse.App.Services;
using AICreditPulse.Core;
using AICreditPulse.Core.Http;
using AICreditPulse.Core.Models;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.App.ViewModels;

/// <summary>
/// Application state and the refresh loop. One snapshot feeds the main window,
/// the tray flyout, the tray gauge and the taskbar overlay, so every surface
/// agrees on what is visible and what the worst status is.
/// </summary>
public sealed class AppState : ObservableObject
{
    public static AppState Instance { get; } = new();

    private DispatcherTimer? _refreshTimer;
    private DispatcherTimer? _statusTimer;
    private bool _refreshing;
    private bool _refreshPending;
    private bool _forcePending;
    private bool _initialized;
    private string _statusMessage = "";

    private AppState() { }

    public AppSettings Settings { get; private set; } = new();
    public ObservableCollection<ProviderRowViewModel> BuiltinRows { get; } = [];
    public ObservableCollection<CustomProviderViewModel> CustomItems { get; } = [];
    public ObservableCollection<object> AllRows { get; } = [];
    public IReadOnlyList<int> RefreshChoices { get; } = [2, 5, 10];

    public event EventHandler? StateChanged;

    /// <summary>Raised after a refresh when alerts are on and something newly turned red.</summary>
    public event EventHandler<IReadOnlyList<LimitAlert>>? AlertsRaised;

    public bool IsRefreshing
    {
        get => _refreshing;
        private set => SetProperty(ref _refreshing, value);
    }

    public double CombinedUsd { get; private set; }
    public double CombinedCredits { get; private set; }
    public string TotalText { get; private set; } = "—";
    /// <summary>False when every provider is unticked.</summary>
    public bool HasShownRows { get; private set; } = true;
    public MenubarStatus WorstStatus { get; private set; } = MenubarStatus.Grey;
    public Brush StatusBrush => WorstStatus switch
    {
        MenubarStatus.Green => ProviderPresentation.Green,
        MenubarStatus.Amber => ProviderPresentation.Amber,
        MenubarStatus.Red => ProviderPresentation.Red,
        _ => ProviderPresentation.Grey,
    };
    public string StatusSummary => WorstStatus switch
    {
        MenubarStatus.Green => "All visible providers are within limits",
        MenubarStatus.Amber => "A visible provider is approaching a limit",
        MenubarStatus.Red => "A limit is reached or a provider failed",
        _ => "Some providers are idle or unconfigured",
    };

    public string ConfiguredText
    {
        get
        {
            var keys = BuiltinRows.Where(r => r.HasKeyField).Select(r => r.EnvKey!)
                .Concat(CustomItems.Where(c => !c.IsNew).Select(c => c.EnvKey))
                .ToList();
            var configured = keys.Count(key => EnvStore.Shared.IsConfigured(key));
            return $"{configured} of {keys.Count} keys set";
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (!SetProperty(ref _statusMessage, value)) return;
            OnPropertyChanged(nameof(HasStatusMessage));
        }
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    public void Initialize(AppSettings settings)
    {
        if (_initialized) return;
        _initialized = true;
        Settings = settings;
        Settings.Normalize();

        // First launch creates the same editable skeleton as macOS. Empty writes
        // never erase a key already in the file (the no-clobber rule).
        try
        {
            EnvStore.Shared.Update(new Dictionary<string, string>
            {
                ["OPENROUTER_API_KEY"] = "",
                ["DEEPSEEK_API_KEY"] = "",
                ["GLM_API_KEY"] = "",
                ["CLAUDE_CODE_OAUTH_TOKEN"] = "",
                ["ILMU_CONSOLE_COOKIE"] = "",
                ["HERMES_CUSTOM_ILMU_COOKIE"] = "",
                ["OPENCODE_API_KEY"] = "",
                ["NOUS_PORTAL_TOKEN"] = "",
            });
        }
        catch (Exception)
        {
            // A read-only profile still lets the app show unconfigured rows.
        }

        foreach (var adapter in ProviderRegistry.Builtin)
        {
            BuiltinRows.Add(new ProviderRowViewModel(adapter, this));
        }
        ReconcileCustomItems();
        ApplyVisibilityToRows();
        RebuildAllRows();
        ApplyTimer();

        EnvStore.Shared.Changed += OnEnvChanged;
        UpdateTotals();
    }

    public void Start()
    {
        _ = RefreshAsync();
    }

    private void OnEnvChanged(object? sender, EnvChangedEventArgs e)
    {
        // Only names whose value really changed arrive here (EnvStore diffs).
        // Forget just those providers' cached answers — a rotated key takes
        // effect now — and run a normal refresh, so unrelated providers and the
        // billable Z.ai probe keep their caches (macOS parity: a non-forced pull).
        var names = e.Names.ToList();
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            ProviderRegistry.InvalidateForEnvNames(names);
            foreach (var row in BuiltinRows) row.RefreshConfigured();
            foreach (var item in CustomItems) item.RefreshConfigured();
            UpdateConfigured();
            _ = RefreshAsync();
        });
    }

    /// <summary>
    /// One refresh at a time. A request that arrives mid-refresh is not dropped:
    /// it is coalesced into a single follow-up run (rev. 1 lost key changes that
    /// landed while a pull was in flight).
    /// </summary>
    public async Task RefreshAsync(bool force = false)
    {
        if (!_initialized) return;
        if (_refreshing)
        {
            _refreshPending = true;
            _forcePending |= force;
            return;
        }
        IsRefreshing = true;
        try
        {
            if (force) ProviderRegistry.ClearCaches();
            var snapshot = await ProviderRegistry.SnapshotAsync();
            foreach (var row in BuiltinRows)
            {
                var result = snapshot.Providers.FirstOrDefault(p => p.Id == row.Id) ??
                             ProviderResult.Unavailable(row.Id, row.Label, row.Adapter.Kind,
                                 row.Adapter.Unit, "provider data unavailable");
                row.UpdateResult(result);
            }
            foreach (var item in CustomItems.Where(c => !c.IsNew))
            {
                var result = snapshot.Providers.FirstOrDefault(p => p.Id == item.Id);
                if (result is not null) item.UpdateResult(result);
            }
            UpdateTotals();
            UpdateConfigured();
            CheckAlerts();
        }
        catch (Exception)
        {
            ReportStatus("Refresh failed — will retry on the next interval");
        }
        finally
        {
            IsRefreshing = false;
        }

        if (_refreshPending && _initialized)
        {
            var followForce = _forcePending;
            _refreshPending = false;
            _forcePending = false;
            await RefreshAsync(followForce);
        }
    }

    private void UpdateTotals()
    {
        var visible = BuiltinRows
            .Where(row => row.IsVisible && row.Result is not null)
            .Select(row => row.Result!)
            .Concat(CustomItems
                .Where(item => !item.IsNew && item.IsVisible && item.Result is not null)
                .Select(item => item.Result!))
            .ToList();

        CombinedUsd = Math.Round(visible
            .Where(p => p.Kind == ProviderKind.Balance && p.Ok && p.Value is not null &&
                        string.Equals(p.Unit, "USD", StringComparison.OrdinalIgnoreCase))
            .Sum(p => p.Value ?? 0), 2);
        CombinedCredits = Math.Round(visible
            .Where(p => p.Kind == ProviderKind.Balance && p.Ok && p.Value is not null &&
                        string.Equals(p.Unit, "CREDITS", StringComparison.OrdinalIgnoreCase))
            .Sum(p => p.Value ?? 0), 2);

        TotalText = ProviderPresentation.TotalText(CombinedUsd, CombinedCredits);
        HasShownRows = BuiltinRows.Any(r => r.IsVisible) || CustomItems.Any(c => !c.IsNew && c.IsVisible);
        OnPropertyChanged(nameof(HasShownRows));
        WorstStatus = MenubarStatusMath.Worst(visible);

        OnPropertyChanged(nameof(CombinedUsd));
        OnPropertyChanged(nameof(CombinedCredits));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(WorstStatus));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(StatusSummary));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateConfigured()
    {
        OnPropertyChanged(nameof(ConfiguredText));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----------------------------------------------------------- visibility

    public IReadOnlyList<string> AllProviderIds =>
        BuiltinRows.Select(row => row.Id)
            .Concat(CustomItems.Where(c => !c.IsNew).Select(c => c.Id))
            .ToList();

    public bool GetVisibility(string id)
    {
        if (!Settings.VisibilityConfigured) return true;
        return Settings.VisibleProviderIds.Contains(id);
    }

    public void SetProviderVisible(string id, bool visible)
    {
        if (!Settings.VisibilityConfigured)
        {
            Settings.VisibleProviderIds = AllProviderIds.ToList();
            Settings.VisibilityConfigured = true;
        }
        if (visible)
        {
            if (!Settings.VisibleProviderIds.Contains(id)) Settings.VisibleProviderIds.Add(id);
        }
        else
        {
            Settings.VisibleProviderIds.Remove(id);
        }
        Settings.Save();
        ApplyVisibilityToRows();
        UpdateTotals();
    }

    private void ApplyVisibilityToRows()
    {
        foreach (var row in BuiltinRows) row.SetVisibleSilently(GetVisibility(row.Id));
        foreach (var item in CustomItems.Where(c => !c.IsNew))
        {
            item.SetVisibleSilently(GetVisibility(item.Id));
        }
    }

    private void AddVisibleIfNeeded(string id)
    {
        if (!Settings.VisibilityConfigured) return;
        if (!Settings.VisibleProviderIds.Contains(id))
        {
            Settings.VisibleProviderIds.Add(id);
            Settings.Save();
            ApplyVisibilityToRows();
        }
    }

    private void RemoveVisible(string id)
    {
        if (!Settings.VisibleProviderIds.Remove(id)) return;
        Settings.Save();
        ApplyVisibilityToRows();
    }

    // ------------------------------------------------------------- custom CRUD

    private void ReconcileCustomItems()
    {
        var configs = CustomProviderStore.Load();
        var ids = configs.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in CustomItems.Where(c => !c.IsNew && !ids.Contains(c.Id)).ToList())
        {
            CustomItems.Remove(stale);
        }
        foreach (var config in configs)
        {
            if (CustomItems.Any(c => !c.IsNew && c.Id == config.Id)) continue;
            CustomItems.Add(new CustomProviderViewModel(config, this, isNew: false));
        }
        // A new, unsaved editor stays on top of the persisted list.
        RebuildAllRows();
    }

    public CustomProviderViewModel AddCustomItem()
    {
        var item = new CustomProviderViewModel(new CustomProviderConfig(), this, isNew: true);
        CustomItems.Add(item);
        RebuildAllRows();
        return item;
    }

    public bool SaveCustom(CustomProviderViewModel item)
    {
        var configs = CustomItems
            .Where(c => !c.IsNew && c.Id.Length > 0 && c.Id != item.Id)
            .Select(c => c.ToConfig())
            .ToList();
        configs.Add(item.ToConfig());
        try
        {
            CustomProviderStore.Save(configs);
        }
        catch (Exception)
        {
            ReportStatus("Couldn't save the custom provider list");
            return false;
        }
        AddVisibleIfNeeded(item.Id);
        item.RefreshLabel();
        RebuildAllRows();
        ProviderHttp.Invalidate(ProviderRegistry.CacheKeyPrefix(new CustomProviderAdapter(item.ToConfig())));
        _ = RefreshAsync();
        return true;
    }

    public void DeleteCustom(CustomProviderViewModel item)
    {
        var configs = CustomItems
            .Where(c => !c.IsNew && c.Id != item.Id)
            .Select(c => c.ToConfig())
            .ToList();
        try
        {
            CustomProviderStore.Save(configs);
        }
        catch (Exception)
        {
            ReportStatus("Couldn't save the custom provider list");
            return;
        }
        try
        {
            EnvStore.Shared.Remove(item.EnvKey);
        }
        catch (Exception)
        {
            ReportStatus("Couldn't remove the provider key from .env");
        }
        RemoveVisible(item.Id);
        CustomItems.Remove(item);
        RebuildAllRows();
        UpdateTotals();
        _ = RefreshAsync();
    }

    public void CancelCustom(CustomProviderViewModel item)
    {
        if (!item.IsNew) return;
        CustomItems.Remove(item);
        RebuildAllRows();
    }

    public string EnsureUniqueCustomId(string baseSlug)
    {
        var taken = CustomItems.Select(c => c.Id)
            .Concat(CustomProviderStore.Load().Select(c => c.Id))
            .Where(id => id.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(baseSlug)) return baseSlug;
        for (var suffix = 2; suffix < 1000; suffix++)
        {
            var candidate = $"{baseSlug}-{suffix}";
            if (!taken.Contains(candidate)) return candidate;
        }
        return baseSlug + "-" + Guid.NewGuid().ToString("N")[..6];
    }

    public void RebuildAllRows()
    {
        AllRows.Clear();
        foreach (var row in BuiltinRows) AllRows.Add(row);
        foreach (var item in CustomItems.Where(c => !c.IsNew)) AllRows.Add(item);
    }

    // -------------------------------------------------------------- settings

    public int RefreshMinutes
    {
        get => Settings.RefreshMinutes;
        set
        {
            if (value is not (2 or 5 or 10) || Settings.RefreshMinutes == value) return;
            Settings.RefreshMinutes = value;
            Settings.Save();
            ApplyTimer();
            OnPropertyChanged();
        }
    }

    public bool ShowWindowOnLaunch
    {
        get => Settings.ShowWindowOnLaunch;
        set
        {
            if (Settings.ShowWindowOnLaunch == value) return;
            Settings.ShowWindowOnLaunch = value;
            Settings.Save();
            OnPropertyChanged();
        }
    }

    public bool LimitAlertsEnabled
    {
        get => Settings.LimitAlertsEnabled;
        set
        {
            if (Settings.LimitAlertsEnabled == value) return;
            Settings.LimitAlertsEnabled = value;
            // Switching on reports whatever is red right now.
            Settings.AlertState.Clear();
            Settings.Save();
            OnPropertyChanged();
            if (value) CheckAlerts();
        }
    }

    private void CheckAlerts()
    {
        if (!Settings.LimitAlertsEnabled) return;
        var visible = BuiltinRows.Where(r => r.IsVisible && r.Result is not null).Select(r => r.Result!)
            .Concat(CustomItems.Where(c => !c.IsNew && c.IsVisible && c.Result is not null).Select(c => c.Result!));
        var before = Settings.AlertState.ToList();
        var alerts = LimitAlerts.Evaluate(visible, Settings.AlertState, DateTimeOffset.UtcNow);
        if (!before.SequenceEqual(Settings.AlertState)) Settings.Save();
        if (alerts.Count > 0) AlertsRaised?.Invoke(this, alerts);
    }

    public bool KeepOnTaskbar
    {
        get => Settings.KeepOnTaskbar;
        set
        {
            if (Settings.KeepOnTaskbar == value) return;
            Settings.KeepOnTaskbar = value;
            Settings.Save();
            OnPropertyChanged();
        }
    }

    public bool HideWindowAtLoginLaunch
    {
        get => Settings.HideWindowAtLoginLaunch;
        set
        {
            if (Settings.HideWindowAtLoginLaunch == value) return;
            Settings.HideWindowAtLoginLaunch = value;
            Settings.Save();
            OnPropertyChanged();
        }
    }

    public bool StartWithWindows
    {
        get => StartupRegistration.IsEnabled;
        set
        {
            if (StartupRegistration.Apply(value))
            {
                OnPropertyChanged();
            }
            else
            {
                ReportStatus("Couldn't update the Windows startup entry");
                OnPropertyChanged();
            }
        }
    }

    private void ApplyTimer()
    {
        _refreshTimer?.Stop();
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(Settings.RefreshMinutes) };
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
        _refreshTimer.Start();
    }

    public void ReportStatus(string message)
    {
        StatusMessage = message;
        _statusTimer?.Stop();
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer?.Stop();
            StatusMessage = "";
        };
        _statusTimer.Start();
    }

    public void Shutdown()
    {
        _initialized = false;
        _refreshTimer?.Stop();
        _statusTimer?.Stop();
        EnvStore.Shared.Changed -= OnEnvChanged;
    }
}
