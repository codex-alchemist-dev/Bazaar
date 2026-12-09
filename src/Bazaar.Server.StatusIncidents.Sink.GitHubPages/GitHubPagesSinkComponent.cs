using Bazaar.Resilience;
using Bazaar.Server.Identity.GitHubApp;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.StatusIncidents.Sink.GitHubPages;

/// <summary>
/// The GitHub Pages sink as a provider module (doc 77 section 4.2). Configuration under <c>Bazaar:StatusIncidents:Sinks:GitHubPages</c>:
/// <c>Repository</c> (owner/name, required), <c>Branch</c>, <c>PathPrefix</c>. With no repository no sink is registered. The GitHub App
/// installation token comes from the Identity Service through <see cref="ISinkCredentialLeaser"/> (soft edge to <c>github</c>); there is
/// no machine account or personal token. The enabled row needs owner approval because it creates a public endpoint.
/// </summary>
public sealed class GitHubPagesSinkComponent : ICdaxModule
{
    public const string SectionName = "Bazaar:StatusIncidents:Sinks:GitHubPages";
    public const string HttpClientName = "status-github-pages";

    public static readonly SettingKey<bool> Enabled = new(
        StatusSettingNames.SinkEnabled(GitHubPagesStatusSink.SinkId), false, SettingScope.Install, SettingRole.Operator,
        "Publish the status snapshot to a dedicated GitHub Pages repository. Git keeps history, so removed text stays visible there. Needs owner approval.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v);

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "status-sink-github-pages",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["status-incidents"],
        Provides: ["feature:status-sink-github-pages"],
        SoftDependsOn: ["github"],
        EnabledByDefault: false,
        Description: "Status page sink that commits the static snapshot to a dedicated GitHub Pages repository as a GitHub App.",
        Tags: ["status", "provider", "sink"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<ISettingContribution>(new SinkSettings());

        var section = configuration.GetSection(SectionName);
        var repository = section["Repository"];
        if (string.IsNullOrWhiteSpace(repository) || repository.Count(c => c == '/') != 1)
        {
            return;
        }

        var options = new GitHubPagesOptions(repository, section["Branch"] ?? "main", section["PathPrefix"] ?? string.Empty,
            GitHubEndpointSettings.ParseApiBaseAddress(configuration[GitHubEndpointSettings.ApiBaseAddressKey]).AbsoluteUri);
        services.AddBazaarHttpClient(HttpClientName);
        services.AddSingleton<IGitHubContentsClient>(sp => new GitHubContentsHttpClient(sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName)));
        services.AddSingleton<IStatusSink>(sp => new GitHubPagesStatusSink(options, sp.GetRequiredService<IGitHubContentsClient>(), sp.GetService<ISinkCredentialLeaser>()));
    }

    private sealed class SinkSettings : ISettingContribution
    {
        public IReadOnlyList<SettingDefinition> Settings { get; } = [Enabled];
    }
}
