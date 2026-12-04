using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using AICreditPulse.Core;
using AICreditPulse.Core.Models;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.App.ViewModels;

public sealed class ProviderRowViewModel : ObservableObject
{
    private readonly AppState _state;
    private ProviderResult? _result;
    private bool _isVisible;
    private bool _isExpanded;
    private bool _savedFlash;
    private bool _isKeyConfigured;
    private DispatcherTimer? _flashTimer;

    public ProviderRowViewModel(IProviderAdapter adapter, AppState state)
    {
        Adapter = adapter;
        _state = state;
        EnvKey = adapter.CredentialHints.FirstOrDefault();
        _isVisible = state.GetVisibility(adapter.Id);
        RefreshConfigured();
    }

    public IProviderAdapter Adapter { get; }
    public string Id => Adapter.Id;
    public string Label => Adapter.Label;
    public string? EnvKey { get; }
    public bool HasKeyField => EnvKey is not null;
    public IReadOnlyList<string> CredentialHints => Adapter.CredentialHints;
    public string AliasesText =>
        CredentialHints.Count > 1
            ? "aliases: " + string.Join(" / ", CredentialHints.Skip(1))
            : "";
    public bool HasAliases => CredentialHints.Count > 1;

    public string HelpNote => Id switch
    {
        "ilmu" => "ILMU wants the ilmu_session cookie, not the sk- key.",
        "opencode" => "Your local OpenCode login is used automatically — a key is optional.",
        "zai" => "A local Z.ai key from ZCode or OpenCode is detected automatically — the field is optional.",
        "commandcode" => "Uses the local Command Code login (%USERPROFILE%\\.commandcode\\auth.json) — nothing to paste.",
        "codex" => "Uses the local Codex login (%USERPROFILE%\\.codex\\auth.json).",
        "claude" => "Uses the local Claude Code login when no token is pasted.",
        "nous" => "Falls back to the Hermes auth.json when no token is pasted.",
        _ => "",
    };

    public string? GetKeyUrl => Id switch
    {
        "deepseek" => "https://platform.deepseek.com/api_keys",
        "openrouter" => "https://openrouter.ai/keys",
        "zai" => "https://z.ai/manage-apikey/apikey-list",
        "opencode" => "https://opencode.ai/console",
        _ => null,
    };
    public bool HasLink => GetKeyUrl is not null;

    public ProviderResult? Result => _result;

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (!SetProperty(ref _isVisible, value)) return;
            _state.SetProviderVisible(Id, value);
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public bool IsKeyConfigured
    {
        get => _isKeyConfigured;
        private set
        {
            if (!SetProperty(ref _isKeyConfigured, value)) return;
            OnPropertyChanged(nameof(ConfiguredGlyph));
            OnPropertyChanged(nameof(ConfiguredBrush));
            OnPropertyChanged(nameof(ConfiguredTooltip));
        }
    }

    public string ConfiguredGlyph => IsKeyConfigured ? "✓" : "○";
    public Brush ConfiguredBrush =>
        IsKeyConfigured ? ProviderPresentation.Green : ProviderPresentation.Grey;
    public string ConfiguredTooltip => EnvKey is null
        ? ""
        : IsKeyConfigured ? $"{EnvKey} has a value" : $"{EnvKey} is empty";

    public bool SavedFlash
    {
        get => _savedFlash;
        private set => SetProperty(ref _savedFlash, value);
    }

    public string Plan => _result?.Plan ?? "";
    public bool HasPlan => !string.IsNullOrWhiteSpace(Plan);

    public string Headline => ProviderPresentation.Headline(_result);
    public string Detail => _result?.Detail ?? "";
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

    public string ErrorText => _result is { Ok: false, Error: { } error } ? error : "";
    public bool HasError => ErrorText.Length > 0;
    public Brush ErrorBrush =>
        _result?.IsUnconfigured == true
            ? ProviderPresentation.SecondaryText
            : ProviderPresentation.Red;

    public Brush DotBrush => ProviderPresentation.DotBrush(_result);
    public ObservableCollection<UsageWindowViewModel> Windows { get; } = [];
    public bool HasWindows => Windows.Count > 0;

    public void UpdateResult(ProviderResult result)
    {
        _result = result;
        ProviderPresentation.FillWindows(result, Windows);
        OnPropertyChanged(nameof(Result));
        OnPropertyChanged(nameof(Plan));
        OnPropertyChanged(nameof(HasPlan));
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ErrorBrush));
        OnPropertyChanged(nameof(DotBrush));
        OnPropertyChanged(nameof(Windows));
        OnPropertyChanged(nameof(HasWindows));
        RefreshConfigured();
    }

    public void SetVisibleSilently(bool visible)
    {
        if (_isVisible == visible) return;
        _isVisible = visible;
        OnPropertyChanged(nameof(IsVisible));
    }

    public void RefreshConfigured()
    {
        IsKeyConfigured = EnvKey is not null && EnvStore.Shared.IsConfigured(EnvKey);
    }

    public void SaveKey(string key)
    {
        if (EnvKey is null || string.IsNullOrWhiteSpace(key)) return;
        try
        {
            EnvStore.Shared.Update(new Dictionary<string, string> { [EnvKey] = key });
            SavedFlash = true;
            _flashTimer?.Stop();
            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _flashTimer.Tick += (_, _) =>
            {
                _flashTimer?.Stop();
                SavedFlash = false;
            };
            _flashTimer.Start();
            RefreshConfigured();
            // No explicit refresh: EnvStore raises Changed for this key only when
            // its value actually changed, and AppState invalidates + refreshes.
            _state.UpdateConfigured();
        }
        catch (Exception)
        {
            _state.ReportStatus("Couldn't write .env");
        }
    }
}
