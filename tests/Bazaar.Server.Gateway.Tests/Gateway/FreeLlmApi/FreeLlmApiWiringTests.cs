using System.Text.Json;
using Bazaar.Server.Gateway.DefaultRoutes;
using Bazaar.Server.Gateway.FreeLlmApi;
using Bazaar.Server.Secrets;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Tests.Gateway.FreeLlmApi;

/// <summary>
/// FreeLLMAPI guided setup is composed, not dead: an enabled component registers it with a durable acknowledgement store, and tells
/// the default-route seeder that a delegated provider is installed. A disabled component registers neither.
/// </summary>
public sealed class FreeLlmApiWiringTests
{
    private static readonly DateTimeOffset _at = new(2026, 11, 30, 9, 30, 0, TimeSpan.Zero);

    private sealed class MemorySettings : ISettingStore
    {
        public Dictionary<string, object> Values { get; } = new(StringComparer.Ordinal);

        public Task<T> GetAsync<T>(SettingKey<T> key, string scopeId = "", CancellationToken cancellationToken = default) =>
            Task.FromResult(Values.TryGetValue(key.Name, out var value) ? (T)value : key.Default);

        public Task<SettingWriteResult> SetAsync<T>(SettingKey<T> key, T value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default)
        {
            Values[key.Name] = value!;
            return Task.FromResult(new SettingWriteResult(key.Name, SettingWriteOutcome.Accepted, ApprovalTier.None, null));
        }

        public Task<SettingWriteResult> SetJsonAsync(string key, JsonElement value, SettingActor actor, string scopeId = "", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class NoSecrets : ISecretResolver
    {
        public bool CanResolve(string reference) => false;

        public ValueTask<string> ResolveAsync(string reference, CancellationToken cancellationToken) => throw new SecretResolutionException(reference, "none");
    }

    private static ServiceProvider Build(bool enabled)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (enabled)
        {
            values["Bazaar:Gateway:FreeLlmApi:Enabled"] = "true";
            values["Bazaar:Gateway:FreeLlmApi:BaseUrl"] = "http://127.0.0.1:3001/v1";
            values["Bazaar:Gateway:FreeLlmApi:ApiKey"] = "env:FREELLMAPI_TEST_KEY";
            values["Bazaar:Gateway:FreeLlmApi:DefaultModel"] = "llama-3.3-70b";
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddCdaxModules(configuration, [new FreeLlmApiComponent()]);
        services.AddSingleton<ISettingStore, MemorySettings>();
        services.AddSingleton<ISecretResolver, NoSecrets>();
        // The gateway and the OpenAI chat adapter belong to other modules; guided setup is built only when both are present.
        services.AddSingleton<Bazaar.Server.Gateway.Policy.IGatewayDirectory, Degradation.StubGatewayDirectory>();
        services.AddSingleton<Bazaar.Server.Gateway.Adapters.IOpenAiChatAdapterFactory, Degradation.StubOpenAiFactory>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public void An_enabled_component_composes_the_guided_setup_over_the_durable_store()
    {
        using var provider = Build(enabled: true);

        Assert.NotNull(provider.GetRequiredService<FreeLlmApiGuidedSetup>());
        Assert.IsType<SettingsWarningAcknowledgementStore>(provider.GetRequiredService<IWarningAcknowledgementStore>());
        Assert.Contains(provider.GetServices<ISettingContribution>(), c => c is FreeLlmApiSettingContribution);
    }

    [Fact]
    public void An_enabled_component_marks_FreeLLMAPI_as_a_delegated_route_provider()
    {
        using var provider = Build(enabled: true);

        Assert.Equal("freellmapi", Assert.Single(provider.GetServices<IDelegatedRouteProvider>()).ProviderId);
    }

    [Fact]
    public void A_disabled_component_registers_no_guided_setup_and_no_delegated_provider()
    {
        using var provider = Build(enabled: false);

        Assert.Null(provider.GetService<FreeLlmApiGuidedSetup>());
        Assert.Empty(provider.GetServices<IDelegatedRouteProvider>());
    }

    [Fact]
    public async Task An_acknowledgement_is_stored_with_its_time_and_the_first_time_is_kept()
    {
        var settings = new MemorySettings();
        using var store = new SettingsWarningAcknowledgementStore(settings);
        var ct = TestContext.Current.CancellationToken;

        await store.RecordAsync(FreeLlmApiWarnings.FreeTierTrainingId, _at, ct);
        await store.RecordAsync(FreeLlmApiWarnings.FreeTierTrainingId, _at.AddDays(3), ct);

        Assert.Equal(_at, await store.GetAsync(FreeLlmApiWarnings.FreeTierTrainingId, ct));
        Assert.Null(await store.GetAsync(FreeLlmApiWarnings.ProviderTermsId, ct));
        Assert.Single((IReadOnlyList<string>)settings.Values[FreeLlmApiSettings.WarningAcknowledgements.Name]);
    }

    [Fact]
    public async Task A_second_store_over_the_same_settings_sees_the_acknowledgement_after_a_restart()
    {
        var settings = new MemorySettings();
        var ct = TestContext.Current.CancellationToken;
        using (var first = new SettingsWarningAcknowledgementStore(settings))
        {
            await first.RecordAsync(FreeLlmApiWarnings.FreeTierTrainingId, _at, ct);
        }

        using var second = new SettingsWarningAcknowledgementStore(settings);

        Assert.Equal(_at, await second.GetAsync(FreeLlmApiWarnings.FreeTierTrainingId, ct));
    }

    [Fact]
    public void The_acknowledgement_setting_refuses_a_malformed_entry()
    {
        Assert.NotNull(FreeLlmApiSettings.WarningAcknowledgements.CheckValue(JsonElement.Parse("""["not-a-timestamp"]""")));
        Assert.Null(FreeLlmApiSettings.WarningAcknowledgements.CheckValue(JsonElement.Parse("""["free-tier-training=2026-11-30T09:30:00.0000000+00:00"]""")));
    }
}
