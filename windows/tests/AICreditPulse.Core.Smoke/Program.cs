using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using AICreditPulse.Core;
using AICreditPulse.Core.Providers;
using AICreditPulse.Core.Http;
using AICreditPulse.Core.Models;
using AICreditPulse.Core.Storage;

var temp = Path.Combine(Path.GetTempPath(), "aicp-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);

// The override must be set before EnvStore.Shared is first touched, so the
// smoke run can never read or write the real key file.
EnvStore.OverridePath = Path.Combine(temp, ".env");

// Sandbox local CLI credential discovery too: on Linux/macOS the user profile
// is $HOME, so point it at an empty temp folder. No real login file is read.
if (!OperatingSystem.IsWindows())
{
    var fakeHome = Path.Combine(temp, "home");
    Directory.CreateDirectory(fakeHome);
    Environment.SetEnvironmentVariable("HOME", fakeHome);
}

// Every provider request goes to canned responses; the suite never hits the network.
var fake = new FakeProviderHandler();
ProviderHttp.UseHandlerForTesting(fake);
var store = EnvStore.Shared;

var passed = 0;
var failed = 0;

void Check(string name, bool condition, string? detail = null)
{
    if (condition)
    {
        passed++;
        Console.WriteLine($"PASS  {name}");
    }
    else
    {
        failed++;
        Console.WriteLine($"FAIL  {name}{(detail is null ? "" : " — " + detail)}");
    }
}

void Section(string name) => Console.WriteLine($"\n== {name} ==");

ProviderResult Usage(double? primary, double? weekly = null, double? monthly = null,
    UsageSemantics semantics = UsageSemantics.Used, string? error = null,
    bool ok = true, bool limitReached = false) => new()
{
    Id = "x",
    Label = "X",
    Kind = ProviderKind.Usage,
    Unit = "%",
    Value = primary,
    Ok = ok,
    Error = error,
    PrimaryUsagePercent = primary,
    WeeklyUsagePercent = weekly,
    MonthlyUsagePercent = monthly,
    UsageSemantics = semantics,
    LimitReached = limitReached,
};

ProviderResult Balance(double? value, string plan = null!, bool unlimited = false,
    string unit = "USD") => new()
{
    Id = "b",
    Label = "B",
    Kind = ProviderKind.Balance,
    Unit = unit,
    Value = value,
    Ok = true,
    Plan = plan,
    Unlimited = unlimited,
};

try
{
    Section("EnvStore");
    store.Update(new Dictionary<string, string>
    {
        ["OPENROUTER_API_KEY"] = "",
        ["DEEPSEEK_API_KEY"] = "",
    });
    Check(".env created", File.Exists(EnvStore.DefaultPath));
    Check("first launch skeleton has all slots",
        File.ReadAllText(EnvStore.DefaultPath).Contains("OPENROUTER_API_KEY="));
    if (!OperatingSystem.IsWindows())
    {
        var mode = File.GetUnixFileMode(EnvStore.DefaultPath);
        Check("mode 600", mode == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
            mode.ToString());
    }

    store.Update(new Dictionary<string, string> { ["OPENROUTER_API_KEY"] = "sk-first" });
    Check("key round-trips", store.Key("OPENROUTER_API_KEY") == "sk-first");
    Check("configured", store.IsConfigured("OPENROUTER_API_KEY"));

    store.Update(new Dictionary<string, string> { ["OPENROUTER_API_KEY"] = "" });
    Check("empty write never erases a stored key",
        store.Key("OPENROUTER_API_KEY") == "sk-first");

    store.Update(new Dictionary<string, string> { ["TEST_MULTILINE"] = "abc\r\ndef" });
    var multiline = store.Key("TEST_MULTILINE") ?? "";
    Check("multi-line paste is sanitized to one line",
        multiline.Contains("abc") && multiline.Contains("def") &&
        !multiline.Contains('\n') && !multiline.Contains('\r'), multiline);

    store.Update(new Dictionary<string, string> { ["TEST_QUOTE"] = "a\"b" });
    Check("quote value round-trips", store.Key("TEST_QUOTE") == "a\"b");

    File.AppendAllText(EnvStore.DefaultPath, "# keep this comment\n");
    store.Update(new Dictionary<string, string> { ["DEEPSEEK_API_KEY"] = "sk-deep" });
    Check("comments preserved", File.ReadAllText(EnvStore.DefaultPath).Contains("# keep this comment"));

    Check("key candidates are ordered and deduped",
        store.KeyCandidates(new[] { "TEST_QUOTE", "DEEPSEEK_API_KEY", "TEST_QUOTE" }).Count == 2);

    store.Remove("TEST_QUOTE");
    Check("remove deletes only the named key",
        store.Key("TEST_QUOTE") is null && store.Key("DEEPSEEK_API_KEY") == "sk-deep");

    Section("Status math");
    Check("green below 60", MenubarStatusMath.Worst(new[] { Usage(59) }) == MenubarStatus.Green);
    Check("amber at 60", MenubarStatusMath.Worst(new[] { Usage(60) }) == MenubarStatus.Amber);
    Check("red at 90", MenubarStatusMath.Worst(new[] { Usage(90) }) == MenubarStatus.Red);
    Check("red at limit", MenubarStatusMath.Worst(new[] { Usage(10, limitReached: true) }) == MenubarStatus.Red);
    Check("grey unconfigured",
        MenubarStatusMath.Worst(new[] { Usage(null, ok: false, error: "no API key") }) == MenubarStatus.Grey);
    Check("red live failure",
        MenubarStatusMath.Worst(new[] { Usage(null, ok: false, error: "provider request failed (HTTP 500)") }) == MenubarStatus.Red);
    Check("zero paid balance is red", MenubarStatusMath.Worst(new[] { Balance(0) }) == MenubarStatus.Red);
    Check("zero free balance stays green (dot is grey)", MenubarStatusMath.Worst(new[] { Balance(0, "Free") }) == MenubarStatus.Green);
    Check("worst promotes grey over green",
        MenubarStatusMath.Worst(new[] { Usage(1), Usage(null, ok: false, error: "no API key") }) == MenubarStatus.Grey);
    Check("worst promotes red over amber",
        MenubarStatusMath.Worst(new[] { Usage(70), Usage(95) }) == MenubarStatus.Red);
    Check("left semantics invert status",
        MenubarStatusMath.Worst(new[] { Usage(5, semantics: UsageSemantics.Left) }) == MenubarStatus.Red);
    Check("left bar percentage",
        Usage(5, semantics: UsageSemantics.Left).BarPercent(5) == 95);
    Check("left caption", Usage(5, semantics: UsageSemantics.Left).WindowCaption(5) == "5% left");
    Check("unconfigured vocabulary", Usage(null, ok: false, error: "no ~/.codex/auth.json").IsUnconfigured);
    Check("expired local logins are idle, not alarm",
        Usage(null, ok: false, error: "OpenCode login expired — run `opencode auth login`").IsUnconfigured &&
        Usage(null, ok: false, error: "no Command Code login — run `commandcode login`").IsUnconfigured);
    Check("free/trial flag", PlanFlags.IsFreeOrTrial("Trial") && PlanFlags.IsFreeOrTrial("none") &&
                             !PlanFlags.IsFreeOrTrial("Pro"));

    Section("Norm");
    var json = JsonNode.Parse("""
        {"n":12.5,"s":"7.25","b":true,"date":"2026-12-03T10:00:00Z","ms":1764832800000}
        """);
    Check("number from JSON", Norm.Number(json?["n"]) == 12.5);
    Check("number from string", Norm.Number(json?["s"]) == 7.25);
    Check("boolean is not a number", Norm.Number(json?["b"]) is null);
    Check("iso date", Norm.Date(json?["date"]) is { } d && d.Year == 2026 && d.Month == 12);
    Check("unix milliseconds", Norm.Date(json?["ms"]) is { } ms && ms.Year == 2025);
    Check("day-only date", Norm.Date(JsonValue.Create("2026-12-03")) is { } day && day.Day == 3);
    Check("numeric-string unix date", Norm.Date(JsonValue.Create("1764832800")) is { } ns && ns.Year == 2025);
    Check("reset from ISO", Norm.Reset(new JsonObject { ["resets_at"] = "2026-12-04T00:00:00Z" }) is not null);
    var resetBase = DateTimeOffset.Parse("2026-12-03T00:00:00Z");
    var resetValue = Norm.Reset(new JsonObject { ["reset_after_seconds"] = 60 }, resetBase);
    Check("reset from seconds", resetValue == resetBase.AddSeconds(60));
    Check("text trims float noise", Norm.Text(JsonValue.Create(1.5)) == "1.5");

    Section("JSON path");
    var customResponse = JsonNode.Parse("""
        {"data":{"items":[{"balance":1.25},{"limit":9}],"total_credits":4.5}}
        """);
    Check("nested path", Norm.Number(JsonPath.Resolve("data.total_credits", customResponse)) == 4.5);
    Check("array index path", Norm.Number(JsonPath.Resolve("data.items[1].limit", customResponse)) == 9);
    Check("missing path", JsonPath.Resolve("data.nope", customResponse) is null);

    Section("Safe vocabulary");
    Check("authored error passes",
        ProviderHttp.Sanitized("no API key") == "no API key");
    Check("HTTP status passes",
        ProviderHttp.Sanitized("provider request failed (HTTP 429)") == "provider request failed (HTTP 429)");
    Check("foreign text is replaced",
        ProviderHttp.Sanitized("your key is sk-secret and the server says") == "provider data unavailable");
    Check("non-3-digit HTTP text is replaced",
        ProviderHttp.Sanitized("provider request failed (HTTP abc)") == "provider data unavailable");

    Section("Custom providers");
    Check("slug", CustomProviderConfig.Slug("My Relay / East") == "my-relay-east");
    Check("env key", new CustomProviderConfig { Id = "relay-east" }.EnvKey == "CUSTOM_RELAY_EAST_API_KEY");
    var configs = new[]
    {
        new CustomProviderConfig
        {
            Id = "relay-east",
            Name = "Relay East",
            AuthStyle = "openai",
            Url = "https://relay.example/balance",
            RemainingPath = "data.total_credits",
            ReportsPercentLeft = false,
            Unit = "USD",
        },
    };
    CustomProviderStore.Save(configs);
    var loaded = CustomProviderStore.Load();
    Check("custom provider round-trips",
        loaded.Count == 1 && loaded[0].Id == "relay-east" &&
        loaded[0].RemainingPath == "data.total_credits");

    Section("Local credential discovery");
    var hermesHome = Path.Combine(temp, "hermes");
    Directory.CreateDirectory(hermesHome);
    File.WriteAllText(Path.Combine(hermesHome, "auth.json"), """
        {"credential_pool":{"nous":[{"access_token":"nous-test-token","portal_base_url":"https://nous.example.test"}]}}
        """);
    var previousHermes = Environment.GetEnvironmentVariable("HERMES_HOME");
    Environment.SetEnvironmentVariable("HERMES_HOME", hermesHome);
    var nousCredential = ModelStore.NousCredential();
    Environment.SetEnvironmentVariable("HERMES_HOME", previousHermes);
    Check("Hermes credential_pool array is read (Nous)",
        nousCredential?.Token == "nous-test-token" &&
        nousCredential?.PortalBaseUrl == "https://nous.example.test",
        nousCredential is null ? "null" : $"{nousCredential.Value.Token} / {nousCredential.Value.PortalBaseUrl}");

    Section("Change events (.env diff)");
    var events = new List<string>();
    void OnChanged(object? sender, EnvChangedEventArgs e) { lock (events) events.AddRange(e.Names); }
    store.Changed += OnChanged;
    store.Update(new Dictionary<string, string> { ["DEEPSEEK_API_KEY"] = "sk-deep" });
    Check("rewriting an identical value raises nothing", events.Count == 0, string.Join(",", events));
    store.Update(new Dictionary<string, string> { ["DEEPSEEK_API_KEY"] = "", ["NEW_EMPTY_SLOT"] = "" });
    Check("launch skeleton (empty slots, no-clobber) raises nothing", events.Count == 0, string.Join(",", events));
    store.Update(new Dictionary<string, string> { ["DEEPSEEK_API_KEY"] = "sk-deep-2" });
    Check("a changed key is reported by name", events.SequenceEqual(new[] { "DEEPSEEK_API_KEY" }), string.Join(",", events));
    events.Clear();
    store.Remove("TEST_MULTILINE");
    Check("a removed key is reported", events.SequenceEqual(new[] { "TEST_MULTILINE" }), string.Join(",", events));
    store.Changed -= OnChanged;
    Check("diff treats absent and empty alike",
        EnvStore.DiffNames(new Dictionary<string, string> { ["A"] = "" }, new Dictionary<string, string>()).Count == 0);

    Section("Cache rules");
    ProviderHttp.ClearCache(includeSticky: true);
    await ProviderHttp.CachedAsync("demo", () => Task.FromResult(1));
    await ProviderHttp.CachedAsync("zai:probe:abc", () => Task.FromResult(2), sticky: true);
    ProviderRegistry.ClearCaches();
    Check("Refresh now keeps billable (sticky) entries",
        !ProviderHttp.IsCached("demo") && ProviderHttp.IsCached("zai:probe:abc"));
    ProviderHttp.Invalidate("zai");
    Check("a credential change drops that provider's sticky entries", !ProviderHttp.IsCached("zai:probe:abc"));
    await ProviderHttp.CachedAsync("openrouter:credits", () => Task.FromResult(3));
    await ProviderHttp.CachedAsync("opencode", () => Task.FromResult(4));
    ProviderHttp.Invalidate("openrouter");
    Check("invalidation is scoped to one provider",
        !ProviderHttp.IsCached("openrouter:credits") && ProviderHttp.IsCached("opencode"));
    Check("custom providers use their own cache prefix",
        ProviderRegistry.CacheKeyPrefix(new CustomProviderAdapter(new CustomProviderConfig { Id = "claude" })) == "custom-claude");

    Section("Adapter fixtures (canned provider responses)");
    ProviderHttp.ClearCache(includeSticky: true);
    store.Update(new Dictionary<string, string> { ["OPENROUTER_API_KEY"] = "sk-or-test" });
    fake.Route("https://openrouter.ai/api/v1/credits", 200, """{"data":{"total_credits":25,"total_usage":7.5}}""");
    fake.Route("https://openrouter.ai/api/v1/key", 200, """{"data":{"limit":null,"usage":7.5,"usage_daily":1.25}}""");
    var openRouter = await new OpenRouterAdapter().FetchAsync();
    Check("OpenRouter reads the wallet (credits - usage)", openRouter.Ok && openRouter.Value == 17.5,
        $"ok={openRouter.Ok} value={openRouter.Value} error={openRouter.Error}");
    Check("OpenRouter key without limit is unlimited", openRouter.Unlimited);
    Check("OpenRouter detail carries key windows", openRouter.Detail.Contains("24h $1.25"), openRouter.Detail);

    ProviderHttp.ClearCache(includeSticky: true);
    fake.Route("https://openrouter.ai/api/v1/key", 200, """{"data":{"limit":10,"limit_remaining":0,"usage":10}}""");
    var limited = await new OpenRouterAdapter().FetchAsync();
    Check("OpenRouter exhausted key limit with a funded wallet is limit-reached",
        limited.Ok && limited.LimitReached && !limited.Unlimited);

    ProviderHttp.ClearCache(includeSticky: true);
    fake.Route("https://openrouter.ai/api/v1/credits", 403, """{"error":{"message":"management key required: sk-secret"}}""");
    var keyOnly = await new OpenRouterAdapter().FetchAsync();
    Check("OpenRouter /credits 403 still shows the key row, without provider text",
        keyOnly.Ok && keyOnly.Value is null && keyOnly.Detail.StartsWith("credit unavailable") &&
        !keyOnly.Detail.Contains("sk-secret"), keyOnly.Detail);

    store.Update(new Dictionary<string, string> { ["DEEPSEEK_API_KEY"] = "sk-ds-test" });
    fake.Route("https://api.deepseek.com/user/balance", 200,
        """{"balance_infos":[{"currency":"USD","total_balance":"14.87","granted_balance":"0","topped_up_balance":"14.87"}]}""");
    var deepSeek = await new DeepSeekAdapter().FetchAsync();
    Check("DeepSeek parses string amounts", deepSeek.Ok && deepSeek.Value == 14.87 && deepSeek.Unit == "USD");

    Section("Billable Z.ai probe");
    ProviderHttp.ClearCache(includeSticky: true);
    store.Update(new Dictionary<string, string> { ["GLM_API_KEY"] = "glm-test-key" });
    fake.Route("https://api.z.ai/api/monitor/usage/quota/limit", 200,
        """{"code":500,"success":false,"msg":"No Coding Plan attached"}""");
    fake.Route("https://api.z.ai/api/paas/v4/chat/completions", 200, """{"id":"chatcmpl-1","choices":[{}]}""");
    var zai = await new ZaiAdapter().FetchAsync();
    Check("Z.ai PAYG funded", zai.Ok && zai.Detail.StartsWith("Funded"), $"{zai.Error} {zai.Detail}");
    ProviderRegistry.ClearCaches();
    await new ZaiAdapter().FetchAsync();
    Check("Refresh now does not buy a second probe", fake.Calls("https://api.z.ai/api/paas/v4/chat/completions") == 1,
        fake.Calls("https://api.z.ai/api/paas/v4/chat/completions").ToString());
    var affected = ProviderRegistry.InvalidateForEnvNames(new[] { "GLM_API_KEY" });
    await new ZaiAdapter().FetchAsync();
    Check("a key change re-probes once, for that provider only",
        affected.SequenceEqual(new[] { "zai" }) &&
        fake.Calls("https://api.z.ai/api/paas/v4/chat/completions") == 2, string.Join(",", affected));

    Section("Legacy data folder migration");
    var legacyDir = Path.Combine(temp, "legacy", "AI Credit Pulse");
    var targetDir = Path.Combine(temp, "legacy", "AI CreditPulse");
    Directory.CreateDirectory(legacyDir);
    File.WriteAllText(Path.Combine(legacyDir, ".env"), "OPENROUTER_API_KEY=\"x\"\n");
    Check("preview folder moves to the product folder",
        EnvStore.MigrateLegacyDirectory(legacyDir, targetDir) && File.Exists(Path.Combine(targetDir, ".env")) &&
        !Directory.Exists(legacyDir));
    Directory.CreateDirectory(legacyDir);
    Check("never overwrites an existing product folder",
        !EnvStore.MigrateLegacyDirectory(legacyDir, targetDir) && Directory.Exists(legacyDir));

    Section("Limit alerts");
    var t0 = DateTimeOffset.Parse("2026-12-05T00:00:00Z");
    var muted = new Dictionary<string, DateTimeOffset?>();
    ProviderResult Window(double pct, DateTimeOffset? reset) => new()
    {
        Id = "w", Label = "W", Kind = ProviderKind.Usage, Unit = "%", Ok = true,
        PrimaryUsagePercent = pct, NextResetAt = reset,
    };
    int Count(ProviderResult row, DateTimeOffset at) => LimitAlerts.Evaluate(new[] { row }, muted, at).Count;
    var reset1 = t0.AddHours(5);
    Check("below 90 is silent", Count(Window(89, reset1), t0) == 0);
    Check("reaching 90 alerts once", Count(Window(90, reset1), t0) == 1 && Count(Window(97, reset1), t0.AddHours(1)) == 0);
    Check("dipping and returning inside the window stays quiet",
        Count(Window(80, reset1), t0.AddHours(2)) == 0 && Count(Window(95, reset1), t0.AddHours(3)) == 0);
    Check("the next window alerts again", Count(Window(95, reset1.AddHours(5)), reset1.AddMinutes(1)) == 1);
    muted.Clear();
    Check("a failed pull neither alerts nor re-arms",
        Count(Balance(0), t0) == 1 &&
        Count(ProviderResult.Unavailable("b", "B", ProviderKind.Balance, "USD", "provider unreachable"), t0) == 0 &&
        Count(Balance(0), t0) == 0);
    Check("recovery re-arms when there is no reset time", Count(Balance(5), t0) == 0 && Count(Balance(0), t0) == 1);
    muted.Clear();
    Check("free plans and unlimited keys stay quiet",
        Count(Balance(0, "Free"), t0) == 0 && Count(Balance(0, unlimited: true), t0) == 0);

    Section("Provider registry");
    Check("nine builtins", ProviderRegistry.Builtin.Count == 9);
    Check("adapter ids are unique",
        ProviderRegistry.Adapters.Select(a => a.Id).Distinct().Count() ==
        ProviderRegistry.Adapters.Count);
    Check("all credential hints are env-shaped",
        ProviderRegistry.Builtin.SelectMany(a => a.CredentialHints)
            .All(h => h.Length > 2 && h.All(c => char.IsUpper(c) || char.IsDigit(c) || c == '_')));
}
finally
{
    store.Dispose();
    try { Directory.Delete(temp, recursive: true); } catch (Exception) { }
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;


/// <summary>Canned provider responses keyed by URL (scheme+host+path).</summary>
sealed class FakeProviderHandler : HttpMessageHandler
{
    private readonly Dictionary<string, (int Status, string Body)> _routes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _calls = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public void Route(string url, int status, string body)
    {
        lock (_gate) _routes[url] = (status, body);
    }

    public int Calls(string url)
    {
        lock (_gate) return _calls.GetValueOrDefault(url);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.GetLeftPart(UriPartial.Path);
        (int Status, string Body) route;
        lock (_gate)
        {
            _calls[url] = _calls.GetValueOrDefault(url) + 1;
            route = _routes.TryGetValue(url, out var found) ? found : (404, "{}");
        }
        return Task.FromResult(new HttpResponseMessage((HttpStatusCode)route.Status)
        {
            Content = new StringContent(route.Body, Encoding.UTF8, "application/json"),
        });
    }
}
