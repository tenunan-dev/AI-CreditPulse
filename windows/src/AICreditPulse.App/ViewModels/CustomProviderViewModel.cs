using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using AICreditPulse.Core;
using AICreditPulse.Core.Models;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.App.ViewModels;

/// <summary>
/// A user-defined provider row: live status when saved, plus an inline editor for
/// the endpoint contract and its credential.
/// </summary>
public sealed class CustomProviderViewModel : ObservableObject
{
    private readonly AppState _state;
    private CustomProviderConfig _config;
    private ProviderResult? _result;
    private bool _isNew;
    private bool _isVisible;
    private bool _isExpanded;
    private bool _isKeyConfigured;
    private bool _savedFlash;
    private string? _formError;
    private DispatcherTimer? _flashTimer;

    public CustomProviderViewModel(CustomProviderConfig config, AppState state, bool isNew)
    {
        _config = config.Clone();
        _state = state;
        _isNew = isNew;
        _isExpanded = isNew;
        _isVisible = isNew || state.GetVisibility(config.Id);
        RefreshConfigured();
    }

    public string Id => _config.Id;
    public bool IsNew
    {
        get => _isNew;
        private set
        {
            if (!SetProperty(ref _isNew, value)) return;
            OnPropertyChanged(nameof(CanDelete));
            OnPropertyChanged(nameof(ShowStatus));
            OnPropertyChanged(nameof(ShowVisibilityToggle));
            OnPropertyChanged(nameof(EditorTitle));
            OnPropertyChanged(nameof(SaveButtonText));
        }
    }

    public bool CanDelete => !IsNew;
    public bool ShowStatus => !IsNew;
    public bool ShowVisibilityToggle => !IsNew;
    public string EditorTitle => IsNew ? "New custom provider" : "Custom provider settings";
    public string SaveButtonText => IsNew ? "Create provider" : "Save changes";

    public string Name
    {
        get => _config.Name;
        set
        {
            if (_config.Name == value) return;
            _config.Name = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Label));
            OnPropertyChanged(nameof(EnvKey));
        }
    }

    public string Label => string.IsNullOrWhiteSpace(Name) ? "New custom provider" : Name;

    public string Url
    {
        get => _config.Url;
        set
        {
            if (_config.Url == value) return;
            _config.Url = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(KeyDestinationText));
            OnPropertyChanged(nameof(IsPlainHttp));
        }
    }

    public IReadOnlyList<string> AuthStyles { get; } = ["openai", "anthropic"];

    /// <summary>True for an unencrypted http:// endpoint (the key would travel in clear text).</summary>
    public bool IsPlainHttp =>
        Uri.TryCreate(Url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp;

    /// <summary>Says plainly where the key goes, before the user pastes it.</summary>
    public string KeyDestinationText =>
        Uri.TryCreate(Url, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http")
            ? IsPlainHttp
                ? $"Your API key will be sent to {uri.Host} WITHOUT encryption (http). Use https unless this is a local relay."
                : $"Your API key will be sent to {uri.Host} with every refresh."
            : "Your API key is sent only to the host in the balance URL.";

    public string AuthStyle
    {
        get => _config.AuthStyle;
        set
        {
            if (_config.AuthStyle == value) return;
            _config.AuthStyle = value;
            OnPropertyChanged();
        }
    }

    public string RemainingPath
    {
        get => _config.RemainingPath;
        set
        {
            if (_config.RemainingPath == value) return;
            _config.RemainingPath = value;
            OnPropertyChanged();
        }
    }

    public string LimitPath
    {
        get => _config.LimitPath ?? "";
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? null : value;
            if (_config.LimitPath == normalized) return;
            _config.LimitPath = normalized;
            OnPropertyChanged();
        }
    }

    public bool ReportsPercentLeft
    {
        get => _config.ReportsPercentLeft;
        set
        {
            if (_config.ReportsPercentLeft == value) return;
            _config.ReportsPercentLeft = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(UnitEnabled));
        }
    }

    public bool UnitEnabled => !ReportsPercentLeft;

    public string Unit
    {
        get => _config.Unit;
        set
        {
            if (_config.Unit == value) return;
            _config.Unit = value;
            OnPropertyChanged();
        }
    }

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isNew) return;
            if (!SetProperty(ref _isVisible, value)) return;
            _state.SetProviderVisible(Id, value);
        }
    }

    public void SetVisibleSilently(bool visible)
    {
        if (_isVisible == visible) return;
        _isVisible = visible;
        OnPropertyChanged(nameof(IsVisible));
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public string EnvKey => _config.Id.Length > 0
        ? _config.EnvKey
        : "CUSTOM_" + CustomProviderConfig.Slug(Name).ToUpperInvariant().Replace('-', '_') + "_API_KEY";

    public bool IsKeyConfigured
    {
        get => _isKeyConfigured;
        private set
        {
            if (!SetProperty(ref _isKeyConfigured, value)) return;
            OnPropertyChanged(nameof(ConfiguredGlyph));
            OnPropertyChanged(nameof(ConfiguredBrush));
        }
    }

    public string ConfiguredGlyph => IsKeyConfigured ? "✓" : "○";
    public Brush ConfiguredBrush =>
        IsKeyConfigured ? ProviderPresentation.Green : ProviderPresentation.Grey;

    public bool SavedFlash
    {
        get => _savedFlash;
        private set => SetProperty(ref _savedFlash, value);
    }

    public string? FormError
    {
        get => _formError;
        private set
        {
            if (!SetProperty(ref _formError, value)) return;
            OnPropertyChanged(nameof(HasFormError));
        }
    }

    public bool HasFormError => !string.IsNullOrWhiteSpace(FormError);

    public ProviderResult? Result => _result;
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

    public void RefreshConfigured()
    {
        IsKeyConfigured = EnvStore.Shared.IsConfigured(EnvKey);
    }

    public void SaveKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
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
            _state.UpdateConfigured();
        }
        catch (Exception)
        {
            FormError = "Couldn't write .env";
        }
    }

    public CustomProviderConfig ToConfig() => new()
    {
        Id = _config.Id,
        Name = Name.Trim(),
        AuthStyle = AuthStyle,
        Url = Url.Trim(),
        RemainingPath = RemainingPath.Trim(),
        LimitPath = string.IsNullOrWhiteSpace(LimitPath) ? null : LimitPath.Trim(),
        ReportsPercentLeft = ReportsPercentLeft,
        Unit = string.IsNullOrWhiteSpace(Unit) ? "USD" : Unit.Trim(),
    };

    public void SaveConfig()
    {
        FormError = null;
        if (string.IsNullOrWhiteSpace(Name))
        {
            FormError = "Name is required.";
            return;
        }
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var url) ||
            (url.Scheme != "https" && url.Scheme != "http"))
        {
            FormError = "URL must be http(s)://…";
            return;
        }
        if (string.IsNullOrWhiteSpace(RemainingPath))
        {
            FormError = "The JSON path to the remaining credit is required.";
            return;
        }

        var tempEnvKey = EnvKey;
        if (_config.Id.Length == 0)
        {
            _config.Id = _state.EnsureUniqueCustomId(CustomProviderConfig.Slug(Name));
        }
        var finalEnvKey = _config.EnvKey;
        if (tempEnvKey != finalEnvKey)
        {
            var key = EnvStore.Shared.Key(tempEnvKey);
            if (!string.IsNullOrWhiteSpace(key))
            {
                EnvStore.Shared.Update(new Dictionary<string, string> { [finalEnvKey] = key });
                EnvStore.Shared.Remove(tempEnvKey);
            }
        }

        _config.Name = Name.Trim();
        _config.Unit = string.IsNullOrWhiteSpace(Unit) ? "USD" : Unit.Trim();
        IsNew = false;
        if (!_state.SaveCustom(this))
        {
            IsNew = true;
            return;
        }
        IsExpanded = false;
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(EnvKey));
        RefreshConfigured();
    }

    public void Delete() => _state.DeleteCustom(this);

    public void Cancel()
    {
        if (IsNew)
        {
            _state.CancelCustom(this);
            return;
        }
        // Revert unsaved edits to the last persisted config, then collapse.
        var fresh = CustomProviderStore.Load().FirstOrDefault(c => c.Id == Id);
        if (fresh is not null)
        {
            _config = fresh.Clone();
            FormError = null;
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Label));
            OnPropertyChanged(nameof(Url));
            OnPropertyChanged(nameof(AuthStyle));
            OnPropertyChanged(nameof(RemainingPath));
            OnPropertyChanged(nameof(LimitPath));
            OnPropertyChanged(nameof(ReportsPercentLeft));
            OnPropertyChanged(nameof(Unit));
            OnPropertyChanged(nameof(UnitEnabled));
            OnPropertyChanged(nameof(EnvKey));
            RefreshConfigured();
        }
        IsExpanded = false;
    }

    public void RefreshLabel()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(EnvKey));
    }
}
