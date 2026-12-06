using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Sources.Chaos;

/// <summary>The chaos source provider (doc 70 section 10.6, PROPOSED). Optional, and off until <c>issuefiler.source.chaos.enabled</c> is on. It reads only <see cref="IChaosFindingFeed"/>.</summary>
public sealed class IssueFilerSourceChaosComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "issue-filer-source-chaos",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["issue-filer"],
        Provides: ["issue-filer-source:chaos"],
        EnabledByDefault: false,
        Description: "Reports sandbox chaos findings (data-loss invariant failures, experiments that missed the abort deadline) to the Issue Filer.",
        Tags: ["issues", "kodo", "chaos"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIssueTemplate, ChaosFindingTemplate>());
        services.AddSingleton<IIssueSignalSource>(sp => sp.GetService<IChaosFindingFeed>() is { } feed
            ? new ChaosIssueSource(feed, sp.GetRequiredService<IOptions<IssueFilerOptions>>())
            : new NoSource());
    }

    private sealed class NoSource : IIssueSignalSource
    {
        public string SourceId => ChaosIssues.SourceId;

        public string SignalKind => ChaosIssues.Kind;

        public async IAsyncEnumerable<IssueSignal> PollAsync(DateTimeOffset since, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            yield break;
        }
    }
}
