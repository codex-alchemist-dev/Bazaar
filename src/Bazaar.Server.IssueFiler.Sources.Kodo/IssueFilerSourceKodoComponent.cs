using Bazaar.Server.Kodo;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler.Sources.Kodo;

/// <summary>The Kodo source provider (doc 70 sections 10.2 and 10.3). Optional and off until <c>issuefiler.source.kodo.enabled</c> is on. It only reads Kodo's snapshot.</summary>
public sealed class IssueFilerSourceKodoComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "issue-filer-source-kodo",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["issue-filer", "kodo"],
        Provides: ["issue-filer-source:kodo"],
        EnabledByDefault: false,
        Description: "Reports sustained red Kodo components and silent modules to the Issue Filer, read from Kodo's status snapshot.",
        Tags: ["issues", "kodo"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIssueTemplate, KodoIncidentTemplate>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIssueTemplate, ModuleSilentTemplate>());
        services.AddSingleton<IIssueSignalSource>(sp => sp.GetService<IKodoStatusSource>() is { } status
            ? new KodoIssueSource(KodoIssues.IncidentKind, status, sp.GetRequiredService<IOptions<IssueFilerOptions>>(), sp.GetService<TimeProvider>())
            : new NoSource(KodoIssues.IncidentKind));
        services.AddSingleton<IIssueSignalSource>(sp => sp.GetService<IKodoStatusSource>() is { } status
            ? new KodoIssueSource(KodoIssues.SilentKind, status, sp.GetRequiredService<IOptions<IssueFilerOptions>>(), sp.GetService<TimeProvider>())
            : new NoSource(KodoIssues.SilentKind));
    }

    private sealed class NoSource(string kind) : IIssueSignalSource
    {
        public string SourceId => KodoIssues.SourceId;

        public string SignalKind => kind;

        public async IAsyncEnumerable<IssueSignal> PollAsync(DateTimeOffset since, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            yield break;
        }
    }
}
