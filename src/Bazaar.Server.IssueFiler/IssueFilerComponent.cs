using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Cdax.Telemetry.Redaction;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.IssueFiler;

/// <summary>
/// The Issue Filer module (doc 70). It takes signals from sources, decides, redacts, rate limits and files through sinks, and keeps an
/// append-only ledger. Optional: shipped but off until the operator enables it, and filing stays off until consent is set. The pipeline
/// and sync run only when the stores and a ledger writer are registered (the Postgres provider); otherwise intake refuses with
/// <c>not_configured</c> and nothing leaves.
/// </summary>
public sealed class IssueFilerComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "issue-filer",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:issue-filer"],
        EnabledByDefault: false,
        Description: "Files tracked issues from signals (crashes, Kodo incidents, loop-guard trips) through pluggable sinks, with consent, redaction, rate limits and an append-only ledger.",
        Tags: ["issues", "operations"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<IssueFilerOptions>().Configure(o => o.ApplyConfiguration(configuration.GetSection(IssueFilerOptions.SectionName)));
        services.AddSingleton<ISettingContribution, IssueFilerSettingContribution>();
        services.TryAddSingleton<IIssueFilerSettingsRefresher>(sp => sp.GetService<ISettingStore>() is { } store
            ? new IssueFilerSettingsRefresher(store, sp.GetRequiredService<IOptions<IssueFilerOptions>>())
            : new NoSettingsRefresher());
        services.TryAddSingleton(new Redactor());
        services.TryAddSingleton(sp => new IssueRedactionGate(sp.GetRequiredService<Redactor>()));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new SinkBreaker(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IIssueSignalIntake>(sp => sp.GetService<IIssueLedgerWriter>() is null
            || sp.GetService<IIssueGroupStore>() is null
            || sp.GetService<IIssueRefStore>() is null
            || sp.GetService<IIssueHoldStore>() is null
            || sp.GetService<IIssueConsentStore>() is null
            || sp.GetService<IIssueRateStore>() is null
                ? new UnconfiguredIntake()
                : ActivatorUtilities.CreateInstance<IssuePipeline>(sp));
        services.TryAddSingleton(sp => ActivatorUtilities.CreateInstance<IssueSyncRunner>(sp));
        services.TryAddSingleton(sp => ActivatorUtilities.CreateInstance<IssueHoldService>(sp));
        services.TryAddSingleton(sp => ActivatorUtilities.CreateInstance<IssueSourcePoller>(sp));
        services.AddHostedService<IssueFilerWorker>();
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Of("configuration", sp => sp.GetRequiredService<IOptions<IssueFilerOptions>>().Value.Validate().Count == 0 ? ProbeOutcome.Ok : ProbeOutcome.Broken),
            ModuleProbe.Of("ledger", sp => sp.GetService<IIssueLedgerWriter>() is null ? ProbeOutcome.NotWired : ProbeOutcome.Ok),
            ModuleProbe.Of("sink", sp => !sp.GetRequiredService<IOptions<IssueFilerOptions>>().Value.Enabled || sp.GetServices<IIssueSink>().Any() ? ProbeOutcome.Ok : ProbeOutcome.NotWired));
    }
}

/// <summary>Intake while the stores are not registered: refuses everything, so nothing leaves.</summary>
internal sealed class UnconfiguredIntake : IIssueSignalIntake
{
    public ValueTask<IntakeResult> SubmitAsync(IssueSignal signal, Principal submittedBy, CancellationToken ct) =>
        ValueTask.FromResult(new IntakeResult(IntakeOutcome.Refused, "not_configured"));
}

/// <summary>Used when no settings store is registered: the configuration values stay.</summary>
internal sealed class NoSettingsRefresher : IIssueFilerSettingsRefresher
{
    public ValueTask RefreshAsync(CancellationToken ct = default) => ValueTask.CompletedTask;
}
