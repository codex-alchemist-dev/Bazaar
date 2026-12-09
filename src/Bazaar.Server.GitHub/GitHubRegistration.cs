using Bazaar.Resilience;
using Bazaar.Server.Git;
using Bazaar.Server.Git.GitHub;
using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.GitHub.Ingress;
using Bazaar.Server.GitHub.Issues;
using Bazaar.Server.GitHub.Pr;
using Bazaar.Server.GitHub.Processing;
using Bazaar.Server.GitHub.Wire;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Wire.Connection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.GitHub;

public static class GitHubRegistration
{
    /// <summary>The resilience client name of the GitHub adapter (doc 52, doc 05 "Outbound resilience").</summary>
    public const string AdapterClientName = "github-adapter";

    /// <summary>Configuration section for the adapter options and the Identity Service token source.</summary>
    public const string ConfigurationSection = "Bazaar:GitHub";

    /// <summary>
    /// Registers the GitHub adapter and the owner-signed merge gate (doc 21). The gate needs an <see cref="Bazaar.Approvals.IOwnerSignatureVerifier"/>,
    /// which <c>AddBazaarApprovals</c> supplies. Tokens come from the Identity Service when
    /// <c>Bazaar:GitHub:IdentityService:BaseAddress</c> is set; otherwise the token provider fails closed, so nothing is sent.
    /// Every registration is TryAdd, so a host or a test can substitute a part first.
    /// </summary>
    /// <summary>
    /// The GitHub installation token provider over the in-process Identity port. With no <see cref="IGitHubAppTokenPort"/> registered it is
    /// <see cref="UnconfiguredGitHubTokenProvider"/>, which fails every call.
    /// </summary>
    public static IGitHubTokenProvider CreateTokenProvider(IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return provider.GetService<IGitHubAppTokenPort>() is { } port
            ? new IdentityServiceGitHubTokenProvider(new InProcessIdentityServiceTokenClient(port), provider.GetService<TimeProvider>())
            : new UnconfiguredGitHubTokenProvider();
    }

    public static IServiceCollection AddBazaarGitHub(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(ConfigurationSection);
        services.TryAddSingleton(GitHubAdapterOptions.FromConfiguration(configuration));
        // No database: the Unavailable stand-in (no rate window is kept; reads are not deferred locally). The Postgres provider
        // (Bazaar.Server.GitHub.Postgres) replaces it when a database exists.
        services.TryAddSingleton<IGitHubRateState>(sp => new UnavailableGitHubRateState(GitHubDegradation.Report(sp, "rate-state")));

        // External issue and pull-request text goes to a reader session; the woken agent gets the validated github_item_triage hand-over (doc 21, doc 15).
        services.AddSingleton(Bazaar.Server.GitHub.Ingress.GitHubItemTriageSchema.Schema);
        // The sink builds the triage route itself when a reader exists (the reader-sessions component composed); without one it never wakes on a stranger's text.

        // Events poller (doc 21, Ingress). Off until Ingress:InstallationId, Ingress:Repositories and a real sink exist.
        services.TryAddSingleton(section.GetSection("Ingress").Get<GitHubIngressOptions>() ?? new GitHubIngressOptions());
        // The real sink needs the GC writer, and the durable directory and inbox writer the Postgres provider registers (AddBazaarGitHubPostgres);
        // the bridge principal is seeded, see GitHubBridgePrincipal. Otherwise the poller stays off (Unwired).
        services.TryAddSingleton<IGitHubEventSink>(sp =>
        {
            if (sp.GetService<Bazaar.Server.Gc.Write.IGcLogWriter>() is not { } writer
                || sp.GetService<IGitHubInboxWriter>() is null || sp.GetService<IGitHubGcDirectory>() is null)
                return new UnwiredGitHubEventSink();
            var triage = sp.GetService<Bazaar.Server.ReaderSessions.IHandoverIntake>() is { } intake
                ? new Bazaar.Server.GitHub.Ingress.GitHubItemTriage(intake, sp.GetService<Bazaar.Server.ReaderSessions.ReaderRouteSettings>() ?? new Bazaar.Server.ReaderSessions.ReaderRouteSettings())
                : null;
            var sink = GitHubPrGcRegistration.Decorate(sp, GitHubIssueGcRegistration.Decorate(sp, new GitHubGcEventSink(writer, sp.GetRequiredService<IGitHubInboxWriter>(), sp.GetRequiredService<IGitHubGcDirectory>(),
                sp.GetRequiredService<GitHubIngressOptions>(), sp.GetRequiredService<ILogger<GitHubGcEventSink>>(), triage)));
            // Server-side PR verification (doc 17): present only when the verification module is installed.
            IGitHubEventSink wired = sp.GetService<Bazaar.Server.Verification.IPullRequestVerificationTrigger>() is { } verification
                ? new PullRequestVerificationEventSink(sink, verification, GitHubEndpointSettings.ParseWebBaseAddress(configuration[GitHubEndpointSettings.WebBaseAddressKey]))
                : sink;
            // RyuseiFuda triggers on pr.merged, pr.closed and pr.review_requested (doc 38): present only when RyuseiFuda is installed.
            IGitHubEventSink withRyusei = sp.GetService<IServiceProviderIsService>()?.IsService(typeof(Bazaar.RyuseiFuda.Orrery.IRyuseiExternalEventSink)) == true
                ? new GitHubRyuseiEventSink(
                    wired, () => sp.GetService<Bazaar.RyuseiFuda.Orrery.IRyuseiExternalEventSink>(),
                    sp.GetRequiredService<GitHubRyuseiOptions>(), sp.GetService<ILogger<GitHubRyuseiEventSink>>())
                : wired;
            // Merges and finished CI runs reach the neutral forge change observers (the Twin's Git adapter, doc 25): present only when a
            // module registered one.
            IGitHubEventSink withChanges = sp.GetService<IServiceProviderIsService>()?.IsService(typeof(Bazaar.Server.Git.IForgeChangeObserver)) == true
                ? new GitHubForgeChangeEventSink(withRyusei, () => sp.GetServices<Bazaar.Server.Git.IForgeChangeObserver>(), sp.GetService<ILogger<GitHubForgeChangeEventSink>>())
                : withRyusei;
            // Merged PRs and merged reverts reach the neutral PR fact observers (the outcome ledger, doc 21): present only when a module registered one.
            return sp.GetService<IServiceProviderIsService>()?.IsService(typeof(Bazaar.Server.Git.IForgePrFactObserver)) == true
                ? new GitHubPrFactEventSink(withChanges, () => sp.GetServices<Bazaar.Server.Git.IForgePrFactObserver>(), sp.GetRequiredService<IGitHubMergedPrLookup>(), sp.GetService<ILogger<GitHubPrFactEventSink>>())
                : withChanges;
        });
        services.TryAddSingleton(section.GetSection("Ryusei").Get<GitHubRyuseiOptions>() ?? new GitHubRyuseiOptions());
        // Clone credential for server-side verification: a dedicated verifier principal, fail closed when unconfigured (PROPOSED, doc 17).
        services.TryAddSingleton(new GitHubVerificationOptions { VerifierPrincipalId = section["Verification:VerifierPrincipalId"] ?? string.Empty });
        services.TryAddSingleton<Bazaar.Server.Verification.IVerificationCloneAuth>(sp => new GitHubVerificationCloneAuth(
            sp.GetService<Bazaar.Server.Identity.GitHubApp.IGitHubAppTokenPort>(),
            sp.GetRequiredService<GitHubVerificationOptions>(),
            sp.GetRequiredService<GitHubIngressOptions>(),
            GitHubEndpointSettings.ParseWebBaseAddress(configuration[GitHubEndpointSettings.WebBaseAddressKey])));
        services.AddBazaarGitHubPrGc(configuration);
        // No-op defaults; the Postgres provider replaces them when a database exists.
        services.TryAddSingleton<IGitHubPrLookup, NoGitHubPrLookup>();
        services.TryAddSingleton<IGitHubMergedPrLookup, NoGitHubMergedPrLookup>();
        // The neutral view for followers (the outcome ledger): merged-PR lookups and agent resolution. The directory comes from the Postgres provider.
        services.TryAddSingleton<GitHubForgePrDirectory>(sp => new GitHubForgePrDirectory(sp.GetRequiredService<IGitHubMergedPrLookup>(), sp.GetRequiredService<IGitHubGcDirectory>()));
        services.TryAddSingleton<Bazaar.Server.Git.IForgeMergedPrLookup>(sp => sp.GetRequiredService<GitHubForgePrDirectory>());
        services.TryAddSingleton<Bazaar.Server.Git.IForgeAgentDirectory>(sp => sp.GetRequiredService<GitHubForgePrDirectory>());
        services.AddBazaarGitHubIssueGc(configuration);
        services.TryAddSingleton<IGitHubDeliveryStore>(sp => new UnavailableGitHubDeliveryStore(GitHubDegradation.Report(sp, "delivery-store")));
        services.TryAddSingleton(sp => new GitHubEventsPoller(
            sp.GetRequiredService<IGitHubEventsSource>(),
            sp.GetRequiredService<IGitHubEventSink>(),
            sp.GetRequiredService<IGitHubDeliveryStore>(),
            sp.GetRequiredService<GitHubIngressOptions>(),
            sp.GetRequiredService<ILogger<GitHubEventsPoller>>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<IGitHubPrLookup>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, GitHubEventsPollingService>(sp => new GitHubEventsPollingService(
            sp.GetRequiredService<GitHubEventsPoller>(),
            sp.GetRequiredService<GitHubIngressOptions>(),
            sp.GetRequiredService<IGitHubEventSink>(),
            sp.GetRequiredService<ILogger<GitHubEventsPollingService>>(),
            sp.GetService<TimeProvider>())));
        // Webhook processor (doc 21, Ingress): reads stored github_delivery rows. Idle unless a real sink and a database exist.
        services.TryAddSingleton(section.GetSection("Processor").Get<GitHubWebhookProcessorOptions>() ?? new GitHubWebhookProcessorOptions());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, GitHubWebhookProcessingService>(sp =>
        {
            var sink = sp.GetRequiredService<IGitHubEventSink>();
            var options = sp.GetRequiredService<GitHubWebhookProcessorOptions>();
            var processor = sink is not UnwiredGitHubEventSink && sp.GetService<IGitHubDeliveryInbox>() is not null
                ? new GitHubWebhookProcessor(sp.GetRequiredService<IGitHubDeliveryInbox>(), sink, sp.GetRequiredService<GitHubIngressOptions>(),
                    options, sp.GetRequiredService<ILogger<GitHubWebhookProcessor>>(), sp.GetService<TimeProvider>(), sp.GetService<IGitHubPrLookup>())
                : null;
            return new GitHubWebhookProcessingService(processor, options, sink, sp.GetRequiredService<ILogger<GitHubWebhookProcessingService>>(), sp.GetService<TimeProvider>());
        }));
        services.TryAddSingleton(section.GetSection("Webhook").Get<Bazaar.Server.GitHub.Webhooks.GitHubWebhookOptions>() ?? new Bazaar.Server.GitHub.Webhooks.GitHubWebhookOptions());

        // Installation tokens come from the Identity Service in-process (IGitHubAppTokenPort, doc 14). Without that port the
        // provider refuses every call (fail closed), so the service graph still resolves.
        services.TryAddSingleton(sp => CreateTokenProvider(sp));

        // One adapter serves the public IGitHubAdapter and the internal merge executor.
        services.AddBazaarHttpClient(AdapterClientName, HttpResilienceProfile.Api());
        services.TryAddSingleton(sp => new GitHubAdapter(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(AdapterClientName),
            sp.GetRequiredService<IGitHubTokenProvider>(),
            sp.GetRequiredService<IGitHubRateState>(),
            sp.GetRequiredService<GitHubAdapterOptions>(),
            sp.GetRequiredService<ILogger<GitHubAdapter>>(),
            sp.GetService<TimeProvider>()));
        services.TryAddSingleton<IGitHubAdapter>(sp => sp.GetRequiredService<GitHubAdapter>());

        // The client PR wire (doc 21): the read model over github_pr and the four owner-only handlers. With no database the read model is
        // empty, so the wire answers an empty list and not_found instead of failing at start.
        services.TryAddSingleton<IGitHubPrReadModel, EmptyGitHubPrReadModel>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireRequestHandler, PrListWireHandler>(sp => new PrListWireHandler(sp.GetRequiredService<IGitHubPrReadModel>(), sp.GetService<TimeProvider>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireRequestHandler, PrSummaryWireHandler>(sp => new PrSummaryWireHandler(sp.GetRequiredService<IGitHubPrReadModel>(), sp.GetService<TimeProvider>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireRequestHandler, PrHunksWireHandler>(sp => new PrHunksWireHandler(sp.GetRequiredService<IForgeRegistry>(), sp.GetRequiredService<IGitHubPrReadModel>(), sp.GetService<TimeProvider>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWireRequestHandler, PrReviewWireHandler>(sp => new PrReviewWireHandler(sp.GetRequiredService<IForgeRegistry>(), sp.GetRequiredService<IGitHubPrReadModel>(), sp.GetService<TimeProvider>())));
        return services;
    }
}
