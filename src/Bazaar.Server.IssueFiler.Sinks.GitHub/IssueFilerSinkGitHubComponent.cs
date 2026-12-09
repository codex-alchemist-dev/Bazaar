using Bazaar.Resilience;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.IssueFiler.Sinks.GitHub;

/// <summary>
/// The GitHub sink provider for the Issue Filer (doc 70 section 5, <c>issue-filer-sink-github</c>). Optional: with no
/// <see cref="IIssueGitHubTokenSource"/> in the container every call fails as <c>token_unavailable</c>, so nothing can leave.
/// </summary>
public sealed class IssueFilerSinkGitHubComponent : ICdaxModule
{
    /// <summary>The named HTTP client, built by the resilience layer.</summary>
    public const string HttpClientName = "issue-filer-github";

    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "issue-filer-sink-github",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["issue-filer"],
        Provides: ["issue-filer-sink:github"],
        EnabledByDefault: false,
        Description: "Files Issue Filer issues, comments, reopens and closes as GitHub issues through an App installation token.",
        Tags: ["issues", "github"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarHttpClient(HttpClientName, HttpResilienceProfile.Api());
        services.TryAddSingleton(sp => new IssueGitHubSink(CreateClient(sp), sp.GetService<IIssueGitHubTokenSource>() ?? new NoTokenSource()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIssueSink, IssueGitHubSink>(sp => sp.GetRequiredService<IssueGitHubSink>()));
    }

    private static HttpClient CreateClient(IServiceProvider sp)
    {
        var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName);
        client.BaseAddress ??= GitHubEndpointSettings.ParseApiBaseAddress(sp.GetService<IConfiguration>()?[GitHubEndpointSettings.ApiBaseAddressKey]);
        return client;
    }

    private sealed class NoTokenSource : IIssueGitHubTokenSource
    {
        public ValueTask<string> GetTokenAsync(string destination, CancellationToken ct) =>
            throw new InvalidOperationException("No GitHub token source is registered.");
    }
}
