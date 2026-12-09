using System.Diagnostics;
using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Narrative;

/// <summary>
/// The optional narrative track (docs/design/76-reimport-and-export-framework.md section 8) as a Bazaar Component: a displayable "why did
/// this change" story kept apart from the raw log, never evidence. Off by default as a module and, inside it, off until
/// <c>narrative.enabled</c> is set. Other modules reference only <see cref="INarrativeSink"/> and fall back to
/// <see cref="NullNarrativeSink"/> when this module is not running. Text comes from templates only (doc 76 section 16 question 6 is open).
/// </summary>
public sealed class NarrativeComponent : ICdaxModule
{
    /// <summary>Migration namespace and history key for this component's SQL. Equals <see cref="ComponentManifest.MigrationNamespace"/>.</summary>
    public const string MigrationProvider = "narrative";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "narrative",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["audit"],
        SoftDependsOn: ["degradation"],
        Provides: ["feature:narrative"],
        EnabledByDefault: false,
        Description: "Optional readable why-did-this-change track per subject, kept apart from the audit log and filtered by source access.",
        Tags: ["narrative", "optional"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<ISettingContribution, NarrativeSettingContribution>();

        services.TryAddSingleton(NarrativeOptions.FromConfiguration(configuration));
        // No database, no narrative store: the stand-in refuses appends (the queued sink counts them as failed) and reads nothing, and
        // health names the missing database until the Postgres provider replaces it (owner, 2026-12-06). InProcessNarrativeStore is a test fake only.
        services.TryAddSingleton<INarrativeStore>(sp => new UnavailableNarrativeStore(
            DatabaseDegradation.Report(sp, ManifestDefinition.Id, "event-store", "Narrative Postgres")));
        services.TryAddSingleton<QueuedNarrativeSink>();
        services.TryAddSingleton<INarrativeSink>(sp => sp.GetRequiredService<QueuedNarrativeSink>());
        services.TryAddSingleton<INarrativeReader>(sp => new NarrativeReader(sp.GetRequiredService<INarrativeStore>(), sp.GetService<INarrativeAccessPolicy>()));
        foreach (var summarizer in NarrativeStages.DefaultSummarizers)
        {
            services.AddSingleton(summarizer);
        }

        services.TryAddSingleton<NarrativeEmitter>();
        services.TryAddSingleton(sp => new NarrativeAuditTrail(sp.GetRequiredService<IAuditLog>(), sp.GetService<TimeProvider>()));
        services.AddSingleton<IModuleHealth>(sp => new NarrativeHealth(Manifest, sp.GetRequiredService<QueuedNarrativeSink>(), sp.GetRequiredService<NarrativeOptions>()));
    }
}

/// <summary>
/// Health (doc 76 section 8.4). Liveness: the write queue is not past <c>narrative.queue_max</c>. Readiness: warns when events were
/// dropped or lost. Self-test: emits a fixture event and reads it back with the access filter on, in a store of its own, so no line is
/// left behind in the real track.
/// </summary>
internal sealed class NarrativeHealth(ComponentManifest manifest, QueuedNarrativeSink sink, NarrativeOptions options) : IModuleHealth
{
    private static readonly Principal _fixtureActor = Principal.System("narrative-self-test");

    public string ModuleId => manifest.Id;

    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } =
        [.. manifest.DependsOn.Select(d => new DependencyDeclaration(d, DependencyKind.Hard))];

    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) =>
        ValueTask.FromResult(sink.Pending > options.QueueMax ? HealthResult.Fail("the narrative queue is past narrative.queue_max") : HealthResult.Pass());

    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverage"] = "probes",
            ["dropped"] = sink.Dropped.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["failed"] = sink.Failed.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        return ValueTask.FromResult(sink.Dropped > 0 || sink.Failed > 0
            ? new HealthResult(HealthStatus.Warn, "narrative events were dropped or lost", facts)
            : new HealthResult(HealthStatus.Pass, null, facts));
    }

    public async ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        var store = new InProcessNarrativeStore();
        var local = new QueuedNarrativeSink(store, new NarrativeOptions { Enabled = true, QueueMax = 4 });
        var evt = new NarrativeEvent(
            Guid.NewGuid(), "self-test", "fixture", "self.test", "fixture line", new Dictionary<string, string>(), _fixtureActor,
            DateTimeOffset.UnixEpoch, NarrativeLinks.None);
        local.Emit(evt);
        await local.FlushAsync(ct).ConfigureAwait(false);

        var allowed = await ReadAsync(store, new FixturePolicy(true), ct).ConfigureAwait(false);
        var denied = await ReadAsync(store, new FixturePolicy(false), ct).ConfigureAwait(false);
        var took = Stopwatch.GetElapsedTime(start);
        return allowed == 1 && denied == 0
            ? new SelfTestResult(HealthStatus.Pass, took)
            : new SelfTestResult(HealthStatus.Fail, took, true, "the fixture line was not stored or the access filter did not hold");
    }

    private static async Task<int> ReadAsync(InProcessNarrativeStore store, INarrativeAccessPolicy policy, CancellationToken ct)
    {
        var count = 0;
        await foreach (var _ in new NarrativeReader(store, policy).ReadAsync("self-test", "fixture", _fixtureActor, ct).ConfigureAwait(false))
        {
            count++;
        }

        return count;
    }

    private sealed class FixturePolicy(bool allow) : INarrativeAccessPolicy
    {
        public ValueTask<bool> CanReadAsync(Principal reader, NarrativeEvent evt, CancellationToken ct) => ValueTask.FromResult(allow);
    }
}
