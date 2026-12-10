using Bazaar.Contracts.Gateway;
using Bazaar.Server.Gateway.Adapters;
using Bazaar.Server.Gateway.Adapters.OpenAi;
using Bazaar.Server.Gateway.Data;
using Bazaar.Server.Gateway.FreeLlmApi;
using Bazaar.Server.Gateway.LocalRuntime;
using Bazaar.Server.Gateway.Pipeline;
using Bazaar.Server.Gateway.Policy;
using Bazaar.Server.Gateway.Seeding;
using Bazaar.Server.Gateway.Usage;
using Bazaar.Server.Secrets;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Providers.LocalRuntime.Tests;

/// <summary>
/// A local model runtime as a config-defined gateway source (docs/design/05-model-gateway.md, "Local runtime source"): off by
/// default, a directory overlay with native identity, an optional key read only through a secret reference, and its own usage
/// label. Every key here is a placeholder, never a credential.
/// </summary>
public sealed class LocalRuntimeTests
{
    private const string _keyReference = "env:LOCAL_RUNTIME_TEST_KEY";
    private const string _baseUrl = "http://127.0.0.1:8081/v1";
    private static readonly string _placeholderKey = "placeholder-" + "local-key";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static (string Key, string Value)[] EnabledValues() =>
    [
        ("Bazaar:Gateway:LocalRuntime:Enabled", "true"),
        ("Bazaar:Gateway:LocalRuntime:BaseUrl", _baseUrl),
        ("Bazaar:Gateway:LocalRuntime:Models:0", "qwen2.5-0.5b"),
    ];

    private static LocalRuntimeOptions Enabled(params string[] models) =>
        new() { Enabled = true, BaseUrl = _baseUrl, Models = [.. models.Length == 0 ? ["qwen2.5-0.5b"] : models] };

    private static ValidateOptionsResult Validate(LocalRuntimeOptions options) =>
        new LocalRuntimeOptionsValidator().Validate(null, options);

    // ---- options ----

    [Fact]
    public void The_source_is_off_by_default_with_the_documented_defaults()
    {
        var options = new LocalRuntimeOptions();

        Assert.False(options.Enabled);
        Assert.Equal(1, options.MaxConcurrency);
        Assert.Equal(900, options.TimeoutSeconds);
        Assert.False(options.HasApiKey);
        Assert.True(Validate(options).Succeeded);
        Assert.True(Validate(new LocalRuntimeOptions { BaseUrl = "not a url", ApiKey = "literal" }).Succeeded);
    }

    [Fact]
    public void An_enabled_config_with_a_url_and_a_model_is_valid_without_a_key()
    {
        Assert.True(Validate(Enabled()).Succeeded);
    }

    [Fact]
    public void A_missing_base_url_fails_and_names_the_setting()
    {
        var options = Enabled();
        options.BaseUrl = "";

        var result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("Bazaar:Gateway:LocalRuntime:BaseUrl is required", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("127.0.0.1:8081/v1")]
    [InlineData("/v1")]
    [InlineData("ftp://127.0.0.1/v1")]
    [InlineData("http://user:pass@127.0.0.1:8081/v1")]
    public void A_relative_non_http_or_credential_bearing_base_url_fails(string baseUrl)
    {
        var options = Enabled();
        options.BaseUrl = baseUrl;

        var result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("Bazaar:Gateway:LocalRuntime:BaseUrl", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Failures!, f => f.Contains("pass@", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://192.168.1.20:11434/v1")]
    [InlineData("https://gpu-box.lan/v1")]
    public void A_runtime_on_another_machine_of_the_operator_is_allowed(string baseUrl)
    {
        var options = Enabled();
        options.BaseUrl = baseUrl;

        Assert.True(Validate(options).Succeeded);
    }

    [Fact]
    public void No_models_fails_and_names_the_setting()
    {
        var options = Enabled();
        options.Models = [" ", ""];

        var result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("Bazaar:Gateway:LocalRuntime:Models must list at least one", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("auto/local")]
    [InlineData("Qwen 2.5")]
    public void A_model_that_cannot_be_a_model_id_and_a_route_name_fails(string model)
    {
        var result = Validate(Enabled(model));

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("Bazaar:Gateway:LocalRuntime:Models", StringComparison.Ordinal));
    }

    [Fact]
    public void Configured_models_are_trimmed_and_listed_once()
    {
        Assert.Equal(["a", "b"], Enabled(" a ", "b", "a").EffectiveModels());
    }

    [Fact]
    public void A_literal_key_is_refused_and_not_echoed()
    {
        var options = Enabled();
        options.ApiKey = _placeholderKey;

        var result = Validate(options);

        var failure = Assert.Single(result.Failures!);
        Assert.Contains("must be a secret reference", failure, StringComparison.Ordinal);
        Assert.DoesNotContain(_placeholderKey, failure, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("env:LOCAL_KEY")]
    [InlineData("file:/run/secrets/local")]
    [InlineData("secret://bazaar/providers/local-runtime/key")]
    public void A_secret_reference_is_accepted_as_the_key(string reference)
    {
        var options = Enabled();
        options.ApiKey = reference;

        Assert.True(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_concurrency_below_one_fails(int value)
    {
        var options = Enabled();
        options.MaxConcurrency = value;

        Assert.Contains(Validate(options).Failures!, f => f.Contains("Bazaar:Gateway:LocalRuntime:MaxConcurrency", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3601)]
    public void A_timeout_out_of_range_fails(int value)
    {
        var options = Enabled();
        options.TimeoutSeconds = value;

        Assert.Contains(Validate(options).Failures!, f => f.Contains("Bazaar:Gateway:LocalRuntime:TimeoutSeconds", StringComparison.Ordinal));
    }

    // ---- directory ----

    private static LocalRuntimeGatewayDirectory Directory(LocalRuntimeOptions options, IGatewayDirectory? inner = null) =>
        new(inner ?? new EmptyDirectory(), options, TimeProvider.System);

    [Fact]
    public async Task The_provider_is_local_openai_chat_with_auth_none_when_no_key_is_set()
    {
        var provider = await Directory(Enabled()).GetProviderAsync("local-runtime", Ct);

        Assert.NotNull(provider);
        Assert.Equal("local", provider.Kind);
        Assert.Equal("openai_chat", provider.Adapter);
        Assert.Equal(_baseUrl, provider.BaseUrl);
        Assert.Equal("none", provider.AuthKind);
        Assert.Null(provider.SecretRef);
        Assert.True(provider.Enabled);
        Assert.True(CredentialKinds.IsAcceptable(provider.AuthKind, provider.SecretRef));
    }

    [Fact]
    public async Task With_a_key_reference_the_provider_uses_an_api_key_and_the_provider_secret_reference()
    {
        var options = Enabled();
        options.ApiKey = _keyReference;

        var provider = await Directory(options).GetProviderAsync("local-runtime", Ct);

        Assert.Equal("api_key", provider!.AuthKind);
        Assert.Equal(LocalRuntimeProvider.SecretRef, provider.SecretRef);
        Assert.True(CredentialKinds.IsAcceptable(provider.AuthKind, provider.SecretRef));
        Assert.DoesNotContain(_keyReference, provider.SecretRef, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_trailing_slash_on_the_base_url_is_removed()
    {
        var options = Enabled();
        options.BaseUrl = _baseUrl + "/";

        Assert.Equal(_baseUrl, (await Directory(options).GetProviderAsync("local-runtime", Ct))!.BaseUrl);
    }

    [Fact]
    public async Task Each_model_is_native_local_and_has_a_priority_route_named_after_it()
    {
        var directory = Directory(Enabled("qwen2.5-0.5b", "llama3.2-1b"));

        foreach (var id in new[] { "qwen2.5-0.5b", "llama3.2-1b" })
        {
            var member = new ModelRef("local-runtime", id);
            var model = await directory.GetModelAsync(member, Ct);
            Assert.NotNull(model);
            Assert.Equal(GatewayIdentity.Native, model.Identity);
            Assert.Equal("local", model.Family);
            Assert.Equal(GwModel.StatusAvailable, model.Status);

            var route = await directory.GetRouteAsync(id, Ct);
            Assert.NotNull(route);
            Assert.Equal(RouteStrategy.Priority, route.Strategy);
            Assert.Equal([member], route.Members);
            Assert.Empty(route.ExpectedSet);
        }
    }

    [Fact]
    public async Task A_model_that_is_not_configured_has_no_model_and_no_route()
    {
        var directory = Directory(Enabled());

        Assert.Null(await directory.GetModelAsync(new ModelRef("local-runtime", "other"), Ct));
        Assert.Null(await directory.GetRouteAsync("other", Ct));
    }

    [Fact]
    public async Task Anything_else_goes_to_the_inner_directory()
    {
        var inner = new EmptyDirectory();
        var directory = Directory(Enabled(), inner);

        await directory.GetProviderAsync("openai", Ct);
        await directory.GetModelAsync(new ModelRef("openai", "gpt"), Ct);
        await directory.GetRouteAsync("agent-default", Ct);

        Assert.Equal(["provider:openai", "model:openai:gpt", "route:agent-default"], inner.Asked);
    }

    [Fact]
    public async Task The_configured_route_wins_over_a_stored_route_of_the_same_name()
    {
        var inner = new EmptyDirectory();
        var route = await Directory(Enabled(), inner).GetRouteAsync("qwen2.5-0.5b", Ct);

        Assert.Equal([new ModelRef("local-runtime", "qwen2.5-0.5b")], route!.Members);
        Assert.Empty(inner.Asked);
    }

    // ---- wiring ----

    [Fact]
    public async Task A_disabled_source_leaves_the_directory_and_the_secret_source_unchanged_and_reads_no_secret()
    {
        var inner = new EmptyDirectory();
        var fallback = new FixedSecretSource("other");
        var resolver = new FixedResolver(_placeholderKey);
        var off = new LocalRuntimeOptions { ApiKey = _keyReference };

        var directory = LocalRuntimeWiring.CreateDirectory(inner, off, TimeProvider.System);

        Assert.Same(inner, directory);
        Assert.Null(await directory.GetProviderAsync("local-runtime", Ct));
        Assert.Same(fallback, LocalRuntimeWiring.CreateProviderSecretSource(off, resolver, fallback));
        Assert.Empty(resolver.Asked);
    }

    [Fact]
    public void An_enabled_source_wraps_the_directory_and_wraps_the_secret_source_only_when_a_key_is_set()
    {
        var withKey = Enabled();
        withKey.ApiKey = _keyReference;

        Assert.IsType<LocalRuntimeGatewayDirectory>(LocalRuntimeWiring.CreateDirectory(new EmptyDirectory(), Enabled(), TimeProvider.System));
        Assert.IsType<LocalRuntimeSecretSource>(
            LocalRuntimeWiring.CreateProviderSecretSource(withKey, new FixedResolver(_placeholderKey), new FixedSecretSource("other")));
        Assert.IsType<FixedSecretSource>(
            LocalRuntimeWiring.CreateProviderSecretSource(Enabled(), new FixedResolver(_placeholderKey), new FixedSecretSource("other")));
    }

    [Fact]
    public void The_http_client_carries_the_configured_timeout()
    {
        var options = Enabled();
        options.TimeoutSeconds = 120;

        using var http = LocalRuntimeWiring.CreateHttpClient(options);

        Assert.Equal(TimeSpan.FromSeconds(120), http.Timeout);
    }

    // ---- secrets ----

    [Fact]
    public async Task The_key_is_read_through_the_configured_reference_for_the_provider_reference_only()
    {
        var resolver = new FixedResolver(_placeholderKey);
        var source = new LocalRuntimeSecretSource(_keyReference, resolver, new FixedSecretSource("other"));

        Assert.Equal(_placeholderKey, await source.ResolveAsync(LocalRuntimeProvider.SecretRef, Ct));
        Assert.Equal([_keyReference], resolver.Asked);

        Assert.Equal("other", await source.ResolveAsync("secret://bazaar/providers/openai/api-key", Ct));
        Assert.Equal([_keyReference], resolver.Asked);
    }

    [Fact]
    public async Task The_key_is_read_again_on_every_call_so_a_rotation_applies_without_a_restart()
    {
        var resolver = new FixedResolver(_placeholderKey);
        var source = new LocalRuntimeSecretSource(_keyReference, resolver, new FixedSecretSource("other"));

        await source.ResolveAsync(LocalRuntimeProvider.SecretRef, Ct);
        resolver.Value = _placeholderKey + "-rotated";

        Assert.Equal(_placeholderKey + "-rotated", await source.ResolveAsync(LocalRuntimeProvider.SecretRef, Ct));
    }

    // ---- startup check ----

    [Fact]
    public async Task The_startup_check_reads_no_secret_when_the_source_is_off_or_has_no_key()
    {
        var resolver = new FixedResolver(_placeholderKey);

        await LocalRuntimeStartupCheck.VerifyKeyAsync(new LocalRuntimeOptions { ApiKey = _keyReference }, resolver, Ct);
        await LocalRuntimeStartupCheck.VerifyKeyAsync(Enabled(), resolver, Ct);

        Assert.Empty(resolver.Asked);
    }

    [Fact]
    public async Task The_startup_check_fails_and_names_the_setting_when_a_configured_key_cannot_be_resolved()
    {
        var options = Enabled();
        options.ApiKey = _keyReference;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => LocalRuntimeStartupCheck.VerifyKeyAsync(options, new FixedResolver(null), Ct));

        Assert.Contains("Bazaar:Gateway:LocalRuntime:ApiKey could not be resolved", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_startup_check_fails_for_an_empty_key()
    {
        var options = Enabled();
        options.ApiKey = _keyReference;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => LocalRuntimeStartupCheck.VerifyKeyAsync(options, new FixedResolver("  "), Ct));
    }

    // ---- usage label and dev seed ----

    [Fact]
    public void The_usage_source_label_is_local()
    {
        Assert.Equal("local", UsageSource.Local);
        Assert.Equal("local", UsageSource.For("local-runtime"));
        Assert.Equal("freellmapi", UsageSource.For("freellmapi"));
        Assert.Equal("anthropic_key", UsageSource.For("anthropic-direct"));
    }

    [Fact]
    public void The_dev_seed_grants_the_listed_models_only_while_the_source_is_on()
    {
        Assert.Empty(DevAgentPolicySeed.EntriesFor(new LocalRuntimeOptions { Models = ["m"] }));
        Assert.Null(DevAgentPolicySeed.PolicyFor(new FreeLlmApiOptions(), new Bazaar.Server.Gateway.AnthropicDirect.AnthropicDirectOptions(), null, new LocalRuntimeOptions { Models = ["m"] }));

        var on = Enabled("m", "n");
        Assert.Equal(["m", "local-runtime:m", "n", "local-runtime:n"], DevAgentPolicySeed.EntriesFor(on));

        var policy = DevAgentPolicySeed.PolicyFor(new FreeLlmApiOptions(), new Bazaar.Server.Gateway.AnthropicDirect.AnthropicDirectOptions(), null, on);
        Assert.NotNull(policy);
        Assert.Equal("m", policy.Value.DefaultRoute);
        Assert.DoesNotContain(policy.Value.Entries, e => e.StartsWith("anthropic", StringComparison.Ordinal));
    }

    // ---- routing adapter ----

    [Fact]
    public async Task Calls_to_the_runtime_base_url_use_the_dedicated_adapter_and_others_pass_through()
    {
        var standard = new RecordingAdapter();
        var local = new RecordingAdapter();
        var adapter = new LocalRuntimeRoutingAdapter(standard, local, _baseUrl + "/");

        await Drain(adapter.StreamAsync(Endpoint(_baseUrl), Request(), Ct));
        await Drain(adapter.StreamAsync(Endpoint("https://api.example/v1"), Request(), Ct));

        Assert.Equal(1, local.Calls);
        Assert.Equal(1, standard.Calls);
    }

    private static ProviderEndpoint Endpoint(string baseUrl) => new(baseUrl, "m", null);

    private static ModelRequest Request() => new("m", "", [], [], null, null, null);

    private static async Task Drain(IAsyncEnumerable<ModelEvent> events)
    {
        await foreach (var _ in events)
        {
        }
    }

    // ---- component ----

    private static ServiceCollection Register(IConfiguration configuration, params ICdaxModule[] extra)
    {
        var services = new ServiceCollection();
        services.AddCdaxModules(configuration, [.. extra, new LocalRuntimeComponent()]);
        return services;
    }

    [Fact]
    public void Manifest_is_a_provider_with_no_hard_dependencies()
    {
        var manifest = new LocalRuntimeComponent().Manifest;

        Assert.Equal("local-runtime", manifest.Id);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.Empty(manifest.DependsOn);
        Assert.Equal(["gateway:provider:local-runtime"], manifest.Provides);
    }

    [Fact]
    public void A_disabled_source_registers_no_options_no_startup_check_no_client_and_no_wrapper()
    {
        var services = Register(Config());

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IHostedService));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IValidateOptions<LocalRuntimeOptions>));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IOpenAiChatAdapterWrapper));
        Assert.DoesNotContain(services, d => d.IsKeyedService && Equals(d.ServiceKey, LocalRuntimeComponent.HttpClientKey));
        Assert.False(LocalRuntimeComponent.IsEnabled(Config()));
    }

    [Fact]
    public void An_enabled_source_binds_its_options_and_registers_the_startup_check()
    {
        var services = Register(Config([.. EnabledValues(), ("Bazaar:Gateway:LocalRuntime:MaxConcurrency", "2")]));
        services.AddSingleton<ISecretResolver>(new FixedResolver(_placeholderKey));

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<LocalRuntimeOptions>>().Value;

        Assert.True(options.Enabled);
        Assert.Equal(_baseUrl, options.BaseUrl);
        Assert.Equal(["qwen2.5-0.5b"], options.EffectiveModels());
        Assert.Equal(2, options.MaxConcurrency);
        Assert.IsType<LocalRuntimeStartupCheckService>(Assert.Single(provider.GetServices<IHostedService>()));
    }

    [Fact]
    public void An_enabled_source_without_a_base_url_or_models_fails_options_validation()
    {
        var services = Register(Config(("Bazaar:Gateway:LocalRuntime:Enabled", "true")));

        using var provider = services.BuildServiceProvider();
        var ex = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<LocalRuntimeOptions>>().Value);

        Assert.Contains("BaseUrl", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Models", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Gateway_on_with_the_component_disabled_fails_startup_and_names_both_settings()
    {
        var configuration = Config([.. EnabledValues(), ("Cdax:Modules:local-runtime:Enabled", "false")]);

        var ex = Assert.Throws<InvalidOperationException>(() => LocalRuntimeComponent.RequireComponentWhenGatewayIsOn(configuration));

        Assert.Contains("Bazaar:Gateway:LocalRuntime:Enabled", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Cdax:Modules:local-runtime:Enabled=false", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Gateway_off_or_component_on_passes_the_startup_rule()
    {
        LocalRuntimeComponent.RequireComponentWhenGatewayIsOn(Config());
        LocalRuntimeComponent.RequireComponentWhenGatewayIsOn(Config(EnabledValues()));
        LocalRuntimeComponent.RequireComponentWhenGatewayIsOn(Config(("Cdax:Modules:local-runtime:Enabled", "false")));
    }

    [Fact]
    public void The_openai_adapter_registration_is_wrapped_for_the_runtime_and_keeps_freellmapi_routing_beside_it()
    {
        var configuration = Config(
        [
            .. EnabledValues(),
            ("Bazaar:Gateway:FreeLlmApi:Enabled", "true"),
            ("Bazaar:Gateway:FreeLlmApi:BaseUrl", "http://127.0.0.1:3001/v1"),
            ("Bazaar:Gateway:FreeLlmApi:ApiKey", "env:FREELLMAPI_TEST_KEY"),
            ("Bazaar:Gateway:FreeLlmApi:DefaultModel", "groq/llama-3.3-70b"),
        ]);
        var services = Register(configuration, new OpenAiChatAdapterComponent(), new FreeLlmApiComponent());
        services.AddSingleton<HttpClient>(new HttpClient());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IGatewayDirectory>(new EmptyDirectory());

        using var provider = services.BuildServiceProvider();
        var registration = provider.GetServices<ModelAdapterRegistration>().Single(r => r.WireName == "openai_chat");
        var adapter = registration.Create(provider);

        // Outermost wrapper is the last registered one; its inner adapter is the other wrapper (FreeLLMAPI routing) around the plain one.
        Assert.IsType<LocalRuntimeRoutingAdapter>(adapter);
        Assert.Equal(2, provider.GetServices<IOpenAiChatAdapterWrapper>().Count(w => w is not null));
    }

    [Fact]
    public void With_the_source_off_the_openai_adapter_registration_is_not_wrapped_for_the_runtime()
    {
        var services = Register(Config(), new OpenAiChatAdapterComponent());
        services.AddSingleton<HttpClient>(new HttpClient());
        services.AddSingleton(TimeProvider.System);

        using var provider = services.BuildServiceProvider();
        var adapter = provider.GetServices<ModelAdapterRegistration>().Single(r => r.WireName == "openai_chat").Create(provider);

        Assert.IsNotType<LocalRuntimeRoutingAdapter>(adapter);
    }

    // ---- fakes ----

    private sealed class RecordingAdapter : IModelAdapter
    {
        public int Calls { get; private set; }

        public AdapterKind Kind => AdapterKind.OpenAiChat;

        public async IAsyncEnumerable<ModelEvent> StreamAsync(ProviderEndpoint endpoint, ModelRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            Calls++;
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class EmptyDirectory : IGatewayDirectory
    {
        public List<string> Asked { get; } = [];

        public ValueTask<GwProvider?> GetProviderAsync(string providerId, CancellationToken cancellationToken)
        {
            Asked.Add($"provider:{providerId}");
            return ValueTask.FromResult<GwProvider?>(null);
        }

        public ValueTask<GwModel?> GetModelAsync(ModelRef model, CancellationToken cancellationToken)
        {
            Asked.Add($"model:{model}");
            return ValueTask.FromResult<GwModel?>(null);
        }

        public ValueTask<GwRoute?> GetRouteAsync(string routeId, CancellationToken cancellationToken)
        {
            Asked.Add($"route:{routeId}");
            return ValueTask.FromResult<GwRoute?>(null);
        }
    }

    private sealed class FixedSecretSource(string value) : IProviderSecretSource
    {
        public ValueTask<string?> ResolveAsync(string secretRef, CancellationToken ct) => ValueTask.FromResult<string?>(value);
    }

    /// <summary>Returns one value for any reference, or fails every resolution when the value is null.</summary>
    private sealed class FixedResolver(string? value) : ISecretResolver
    {
        public string? Value { get; set; } = value;

        public List<string> Asked { get; } = [];

        public bool CanResolve(string reference) => true;

        public ValueTask<string> ResolveAsync(string reference, CancellationToken cancellationToken)
        {
            Asked.Add(reference);
            if (Value is null)
            {
                throw new SecretResolutionException(reference, "not found");
            }

            return ValueTask.FromResult(Value);
        }
    }
}
