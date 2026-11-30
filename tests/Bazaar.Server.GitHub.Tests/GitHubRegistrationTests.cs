using Bazaar.Approvals;
using Bazaar.Server.Git;
using Bazaar.Server.Git.GitHub;
using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.GitHub.Postgres;
using Bazaar.Server.GitHub.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.GitHub.Tests;

/// <summary>The GitHub module composes the adapter and the owner-signed merge gate (doc 21, Merge request path).</summary>
public sealed class GitHubRegistrationTests
{
    private sealed class NoKeys : IOwnerKeyRegistry
    {
        public Task<OwnerDeviceKey?> FindAsync(string deviceId, CancellationToken cancellationToken) => Task.FromResult<OwnerDeviceKey?>(null);
    }

    /// <summary>The forge side is the host's to compose (the neutral git module and the GitHub provider); tests supply a double.</summary>
    internal static void AddForge(IServiceCollection services)
    {
        var forge = new FakeForge();
        services.AddSingleton<IForgeRegistry>(forge);
        services.AddSingleton<IGitHubEventsSource>(forge);
    }

    private static ServiceProvider Build(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value))).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IOwnerKeyRegistry, NoKeys>();
        services.AddSingleton<IOwnerNonceStore, InMemoryOwnerNonceStore>();
        services.AddSingleton<IOwnerSignatureVerifier, OwnerSignatureVerifier>();
        AddForge(services);
        services.AddBazaarGitHub(configuration);
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public void The_adapter_resolves_from_the_module()
    {
        using var provider = Build();

        Assert.Same(provider.GetRequiredService<IGitHubAdapter>(), provider.GetRequiredService<GitHubAdapter>());
    }

    [Fact]
    public void The_four_PR_wire_handlers_and_a_read_model_resolve_from_the_module()
    {
        using var provider = Build();

        var types = provider.GetServices<Bazaar.Server.Wire.Connection.IWireRequestHandler>().Select(h => h.Type).ToHashSet();

        Assert.Superset(
            new HashSet<string> { Bazaar.Contracts.Wire.WireTypes.PrList, Bazaar.Contracts.Wire.WireTypes.PrSummary, Bazaar.Contracts.Wire.WireTypes.PrHunks, Bazaar.Contracts.Wire.WireTypes.PrReview },
            types);
        Assert.IsType<Bazaar.Server.GitHub.Wire.EmptyGitHubPrReadModel>(provider.GetRequiredService<Bazaar.Server.GitHub.Wire.IGitHubPrReadModel>());
    }

    [Fact]
    public async Task Without_an_identity_service_the_token_provider_fails_closed()
    {
        using var provider = Build();
        var tokens = provider.GetRequiredService<IGitHubTokenProvider>();

        Assert.IsType<UnconfiguredGitHubTokenProvider>(tokens);
        await Assert.ThrowsAsync<GitHubTokenException>(() =>
            tokens.GetTokenAsync(new GitHubTokenScope(1, [1], new Dictionary<string, string> { ["pull_requests"] = "write" }), CancellationToken.None));
    }

    [Fact]
    public void A_registered_identity_port_selects_the_in_process_token_provider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.Identity.GitHubApp.IGitHubAppTokenPort>(new FakeTokenPort());
        using var provider = services.BuildServiceProvider();

        Assert.IsType<IdentityServiceGitHubTokenProvider>(GitHubRegistration.CreateTokenProvider(provider));
    }

    [Fact]
    public void Without_an_identity_port_the_token_provider_fails_closed()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();

        Assert.IsType<UnconfiguredGitHubTokenProvider>(GitHubRegistration.CreateTokenProvider(provider));
    }

    [Fact]
    public void Adapter_options_are_read_from_configuration()
    {
        using var provider = Build(("Bazaar:GitHub:Adapter:MaxRetries", "5"));

        Assert.Equal(5, provider.GetRequiredService<GitHubAdapterOptions>().MaxRetries);
    }

    [Fact]
    public void The_webhook_processor_is_registered_and_stays_idle_without_a_real_sink()
    {
        using var provider = Build();

        var service = Assert.Single(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<Bazaar.Server.GitHub.Processing.GitHubWebhookProcessingService>());
        Assert.NotNull(service.DisabledReason);
    }

    [Fact]
    public void The_webhook_processor_runs_with_a_real_sink_and_a_database()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IOwnerKeyRegistry, NoKeys>();
        services.AddSingleton<IOwnerNonceStore, InMemoryOwnerNonceStore>();
        services.AddSingleton<IOwnerSignatureVerifier, OwnerSignatureVerifier>();
        services.AddSingleton<Bazaar.Server.GitHub.Ingress.IGitHubEventSink, NoopSink>();
        AddForge(services);
        using var dataSource = Npgsql.NpgsqlDataSource.Create("Host=localhost;Database=unused");
        services.AddSingleton(dataSource);
        services.AddBazaarGitHub(configuration);
        services.AddBazaarGitHubPostgres();
        using var provider = services.BuildServiceProvider(validateScopes: true);

        var service = Assert.Single(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<Bazaar.Server.GitHub.Processing.GitHubWebhookProcessingService>());
        Assert.Null(service.DisabledReason);
    }

    private sealed class NoopSink : Bazaar.Server.GitHub.Ingress.IGitHubEventSink
    {
        public Task DeliverAsync(Bazaar.Server.GitHub.Ingress.GitHubEventDelivery delivery, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    [Fact]
    public void The_component_manifest_names_the_github_forge()
    {
        var manifest = new GitHubComponent().Manifest;

        Assert.Equal("github", manifest.Id);
        Assert.Contains("forge:github", manifest.Provides);
        // It reaches GitHub through the neutral git module and the GitHub provider, so both start first.
        Assert.Equal(["git", "git-github", "reader-sessions"], manifest.DependsOn);
    }
}

internal sealed class FakeTokenPort : Bazaar.Server.Identity.GitHubApp.IGitHubAppTokenPort
{
    public ValueTask<Bazaar.Server.Identity.GitHubApp.IdentityInstallationToken> MintInstallationTokenAsync(
        string agentId,
        long installationId,
        IReadOnlyList<string> repositoryNames,
        IReadOnlyDictionary<string, string> permissions,
        TimeSpan lifetime,
        CancellationToken cancellationToken) =>
        ValueTask.FromResult(new Bazaar.Server.Identity.GitHubApp.IdentityInstallationToken("ghs_fake", DateTimeOffset.UtcNow.AddHours(1)));
}
