using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Core.Hosting;
using Cdax.Identity.Signing;
using Cdax.Settings;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker.Wag.Setup.Tests;

public sealed class WagSetupStepTests : IDisposable
{
    private const string _good = "https://bazaar.example.org/wag";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-wagsetup-" + Guid.NewGuid().ToString("N"));
    private readonly FakeKeys _keys = new();
    private readonly RecordingAudit _audit = new();

    public void Dispose()
    {
        _keys.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private WagSetupStep Step(bool signing = true, bool audit = true) =>
        new(() => _root, signing ? _keys : null, audit ? _audit : null);

    private string ConfigPath => WagHostConfig.PathFor(_root);

    private static SetupPlan Enabled(params (string, string)[] extra) =>
        Plans.With([("wag.enabled", "true"), ("wag.issuer", $"\"{_good}\""), .. extra]);

    [Fact]
    public async Task A_plan_without_wag_settings_writes_nothing()
    {
        var result = await Step().ApplyAsync(new SetupPlan(), Plans.Context(), default);

        Assert.True(result.Succeeded);
        Assert.False(File.Exists(ConfigPath));
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("http://bazaar.example.org")]
    [InlineData("https://bazaar.example.org/?a=1")]
    [InlineData("https://bazaar.example.org/#f")]
    [InlineData("https://user@bazaar.example.org")]
    [InlineData("not a url")]
    public async Task A_bad_issuer_is_refused_and_nothing_is_written(string issuer)
    {
        _keys.Seed("wag");
        var plan = Plans.With(("wag.enabled", "true"), ("wag.issuer", JsonSerializer.Serialize(issuer)));

        var result = await Step().ApplyAsync(plan, Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain(issuer, result.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(ConfigPath));
        Assert.Empty(_audit.Entries);
    }

    [Theory]
    [InlineData("wag.assertion_seconds", "0")]
    [InlineData("wag.assertion_seconds", "301")]
    [InlineData("wag.max_assertions_per_minute", "0")]
    [InlineData("wag.max_assertions_per_minute", "601")]
    [InlineData("wag.assertion_seconds", "\"60\"")]
    public async Task Out_of_range_numbers_are_refused_not_clamped(string key, string json)
    {
        _keys.Seed("wag");

        var result = await Step().ApplyAsync(Enabled((key, json)), Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(ConfigPath));
    }

    [Theory]
    [InlineData("wag.assertion_seconds", "1")]
    [InlineData("wag.assertion_seconds", "300")]
    [InlineData("wag.max_assertions_per_minute", "1")]
    [InlineData("wag.max_assertions_per_minute", "600")]
    public async Task The_range_edges_are_accepted(string key, string json)
    {
        _keys.Seed("wag");

        var result = await Step().ApplyAsync(Enabled((key, json)), Plans.Context(), default);

        Assert.True(result.Succeeded, result.Message);
    }

    [Fact]
    public async Task Enabling_without_an_issuer_is_refused()
    {
        _keys.Seed("wag");

        var result = await Step().ApplyAsync(Plans.With(("wag.enabled", "true")), Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public async Task Settings_are_written_to_the_host_file_with_defaults_and_audited()
    {
        _keys.Seed("wag");

        var result = await Step().ApplyAsync(Enabled(("wag.assertion_seconds", "45")), Plans.Context(), default);

        Assert.True(result.Succeeded, result.Message);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(ConfigPath));
        var wag = doc.RootElement.GetProperty("Bazaar").GetProperty("Wag");
        Assert.True(wag.GetProperty("Enabled").GetBoolean());
        Assert.Equal(_good, wag.GetProperty("Issuer").GetString());
        Assert.Equal(45, wag.GetProperty("AssertionSeconds").GetInt32());
        Assert.Equal(30, wag.GetProperty("MaxAssertionsPerMinute").GetInt32());
        // Not offered at install: never written, so they stay off.
        Assert.False(wag.TryGetProperty("IncludeNickname", out _));
        Assert.False(wag.TryGetProperty("IncludeRoles", out _));
        Assert.False(wag.TryGetProperty("PublishMetadata", out _));

        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(WagSetupStep.AuditKind, entry.Kind);
        Assert.Equal("operator", entry.OnBehalfOf);
        Assert.Contains(_good, entry.Payload, StringComparison.Ordinal);

        // The file is what the module's own reader accepts.
        var section = new ConfigurationBuilder().AddJsonFile(ConfigPath).Build().GetSection("Bazaar:Wag");
        var options = WagOptions.FromValues(k => section[k]);
        Assert.Null(options.Check());
        Assert.False(options.IncludeNickname);
        Assert.False(options.IncludeRoles);
        Assert.False(options.PublishMetadata);
    }

    [Fact]
    public async Task A_second_apply_changes_and_audits_nothing()
    {
        _keys.Seed("wag");
        var step = Step();
        await step.ApplyAsync(Enabled(), Plans.Context(), default);

        var again = await step.ApplyAsync(Enabled(), Plans.Context("h2"), default);

        Assert.True(again.Succeeded);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task Off_writes_a_disabled_file_and_never_touches_keys()
    {
        var result = await Step(signing: false).ApplyAsync(Plans.With(("wag.enabled", "false")), Plans.Context(), default);

        Assert.True(result.Succeeded, result.Message);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(ConfigPath));
        Assert.False(doc.RootElement.GetProperty("Bazaar").GetProperty("Wag").GetProperty("Enabled").GetBoolean());
        Assert.Equal(0, _keys.Creates);
    }

    [Fact]
    public async Task Without_a_signing_service_it_cannot_enable_and_writes_nothing()
    {
        var result = await Step(signing: false).ApplyAsync(Enabled(), Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.Equal(WagSetupStep.SigningUnavailableMessage, result.Message);
        Assert.Contains("identity signing is not available", result.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(ConfigPath));
        Assert.Empty(_audit.Entries);
        Assert.Equal(WagSetupKeyState.SigningUnavailable, (await Step(signing: false).DescribeKeyAsync(true, default)).State);
    }

    [Fact]
    public async Task Without_an_audit_log_it_cannot_enable_and_writes_nothing()
    {
        _keys.Seed("wag");

        var result = await Step(audit: false).ApplyAsync(Enabled(), Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public async Task A_failing_audit_puts_the_file_back()
    {
        _keys.Seed("wag");
        _audit.Fail = true;

        var result = await Step().ApplyAsync(Enabled(), Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public async Task Rollback_restores_the_previous_file()
    {
        _keys.Seed("wag");
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        var before = WagHostConfig.Render(false, string.Empty, 60, 30);
        File.WriteAllBytes(ConfigPath, before);
        var step = Step();
        var plan = Enabled();
        await step.ApplyAsync(plan, Plans.Context(), default);

        await step.RollbackAsync(plan, Plans.Context(), default);

        Assert.Equal(before, File.ReadAllBytes(ConfigPath));
    }

    [Fact]
    public async Task No_key_and_no_confirmation_creates_nothing_and_shows_no_jwks()
    {
        var result = await Step().ApplyAsync(Enabled(), Plans.Context(), default);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(0, _keys.Creates);
        Assert.DoesNotContain("\"keys\"", result.Message, StringComparison.Ordinal);
        Assert.Contains("wag.create_signing_key", result.Message, StringComparison.Ordinal);
        Assert.Equal(WagSetupKeyState.NoKey, (await Step().DescribeKeyAsync(false, default)).State);
    }

    [Fact]
    public async Task With_confirmation_the_key_is_created_and_the_jwks_matches_it()
    {
        var result = await Step().ApplyAsync(Enabled(("wag.create_signing_key", "true")), Plans.Context(), default);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(1, _keys.Creates);
        var view = await Step().DescribeKeyAsync(false, default);
        Assert.Equal(WagSetupKeyState.Ready, view.State);
        Assert.Contains(view.Jwks!, result.Message, StringComparison.Ordinal);
        Assert.Contains(view.Fingerprint!, result.Message, StringComparison.Ordinal);
        Assert.Contains("\"keyCreated\":true", _audit.Entries[0].Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_existing_key_is_shown_and_not_recreated()
    {
        _keys.Seed("wag");

        var result = await Step().ApplyAsync(Enabled(("wag.create_signing_key", "true")), Plans.Context(), default);

        Assert.True(result.Succeeded);
        Assert.Equal(0, _keys.Creates);
        Assert.DoesNotContain("key created now", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_jwks_has_only_public_fields_and_matches_the_key()
    {
        _keys.Seed("wag");

        var view = await Step().DescribeKeyAsync(false, default);

        using var doc = JsonDocument.Parse(view.Jwks!);
        var key = Assert.Single(doc.RootElement.GetProperty("keys").EnumerateArray());
        Assert.Equal(["alg", "crv", "kid", "kty", "use", "x", "y"], key.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("EC", key.GetProperty("kty").GetString());
        Assert.Equal("P-256", key.GetProperty("crv").GetString());
        Assert.Equal("sig", key.GetProperty("use").GetString());
        Assert.Equal("ES256", key.GetProperty("alg").GetString());
        Assert.Equal("1", key.GetProperty("kid").GetString());
        Assert.Equal("1", view.KeyId);

        var point = _keys.Existing("wag").ExportParameters(false).Q;
        Assert.Equal(point.X, Base64Url.DecodeFromChars(key.GetProperty("x").GetString()!));
        Assert.Equal(point.Y, Base64Url.DecodeFromChars(key.GetProperty("y").GetString()!));
        var spki = _keys.Existing("wag").ExportSubjectPublicKeyInfo();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(spki)), view.Fingerprint);
    }

    [Fact]
    public async Task No_private_material_reaches_the_jwks_message_or_audit()
    {
        _keys.Seed("wag");
        var result = await Step().ApplyAsync(Enabled(), Plans.Context(), default);
        var privateD = Convert.ToBase64String(_keys.Existing("wag").ExportParameters(true).D!);
        var privateDUrl = Base64Url.EncodeToString(_keys.Existing("wag").ExportParameters(true).D!);
        var everything = result.Message + _audit.Entries[0].Payload + File.ReadAllText(ConfigPath) + (await Step().DescribeKeyAsync(false, default)).Jwks;

        Assert.DoesNotContain(privateD, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(privateDUrl, everything, StringComparison.Ordinal);
        Assert.DoesNotContain("\"d\"", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE", everything, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Jwks_refuses_a_key_that_is_not_es256()
    {
        var info = new SigningKeyInfo("wag", 1, SigningAlgorithm.Ed25519, new byte[32], "fp", DateTimeOffset.UnixEpoch, null);

        Assert.Throws<ArgumentException>(() => WagJwks.Build(info));
    }

    [Fact]
    public void The_step_text_says_nickname_and_roles_are_not_offered_at_install()
    {
        // The registry carries exactly the five install keys and none for the per-AS opt-ins or publication.
        var names = WagSetupSettings.All.Select(d => d.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["wag.assertion_seconds", "wag.create_signing_key", "wag.enabled", "wag.issuer", "wag.max_assertions_per_minute"], names);
        Assert.DoesNotContain(names, n => n.Contains("nickname", StringComparison.Ordinal) || n.Contains("roles", StringComparison.Ordinal) || n.Contains("publish", StringComparison.Ordinal));
    }

    [Fact]
    public void The_defaults_are_off_60_and_30()
    {
        Assert.False(WagSetupSettings.Enabled.Default);
        Assert.False(WagSetupSettings.CreateSigningKey.Default);
        Assert.Equal(60, WagSetupSettings.AssertionSeconds.Default);
        Assert.Equal(30, WagSetupSettings.MaxAssertionsPerMinute.Default);
        Assert.Equal(string.Empty, WagSetupSettings.Issuer.Default);
    }

    [Fact]
    public void The_component_is_off_by_default_and_registers_nothing_when_absent()
    {
        Assert.False(WagSetupComponent.ManifestDefinition.EnabledByDefault);
        Assert.False(CdaxModuleRegistration.IsEnabled(new ConfigurationBuilder().Build(), WagSetupComponent.ManifestDefinition));

        // Without the component the service graph holds no WAG step and no WAG setting.
        var services = new ServiceCollection();
        using var provider = services.BuildServiceProvider();
        Assert.DoesNotContain(provider.GetServices<ISetupStep>(), s => s.Id == WagSetupStep.StepId);
        Assert.DoesNotContain(provider.GetServices<ISettingContribution>(), c => c is WagSetupSettingContribution);
    }

    [Fact]
    public void The_component_registers_the_step_and_the_settings_when_installed()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:Host:DataRoot"] = _root }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<ISigningKeyService>(_keys);
        services.AddSingleton<IAuditLog>(_audit);
        new WagSetupComponent().AddServices(services, configuration);
        using var provider = services.BuildServiceProvider();

        var step = Assert.Single(provider.GetServices<ISetupStep>());
        Assert.Equal(WagSetupStep.StepId, step.Id);
        Assert.Equal(1520, step.Order);
        Assert.Single(provider.GetServices<ISettingContribution>().OfType<WagSetupSettingContribution>());
    }

    [Fact]
    public void The_registry_accepts_the_good_plan_values_and_holds_each_to_its_range()
    {
        Assert.Null(WagSetupSettings.Issuer.CheckValue(JsonElement.Parse($"\"{_good}\"")));
        Assert.NotNull(WagSetupSettings.Issuer.CheckValue(JsonElement.Parse("\"http://x.example\"")));
        Assert.NotNull(WagSetupSettings.AssertionSeconds.CheckValue(JsonElement.Parse("301")));
        Assert.NotNull(WagSetupSettings.MaxAssertionsPerMinute.CheckValue(JsonElement.Parse("601")));
    }
}
