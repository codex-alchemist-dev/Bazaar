using Bazaar.Server.CompanyBuild.Postgres;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.ModuleRebuild;

/// <summary>
/// Carries a committed module selection to a running system (docs/design/BAZAAR-COMPONENTS.md section 3, PROPOSED): rebuild the server for
/// the new module set, swap it in through Kodo's A/B slots, rebuild the clients. It ships off (<c>enabledByDefault: false</c>) until the owner
/// switches it on, and every port that is not configured fails closed, so switching it on without a build step, signer and client publisher
/// changes nothing on the server. The signing key's custody is the <c>ModuleRebuild:Signer</c> setting (default <c>none</c>).
/// </summary>
public sealed class ModuleRebuildComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "module-rebuild",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:module-rebuild"],
        SoftDependsOn: ["installed-modules", "company-build", "kodo", "installed-modules-incident-freeze", "update-feed"],
        EnabledByDefault: false,
        Description: "Rebuilds the server and clients for the owner's committed module selection and swaps the server in through Kodo's A/B slots.",
        Tags: ["platform", "optional"]);

    /// <summary>
    /// The distribution trimmer, only when <c>ModuleRebuild:Build:TrimDistribution</c> is true (default false: an uninstalled module is then off in the
    /// new build, as before). <c>ModuleRebuild:Build:DistributionPath</c> names the shipped manifest; the default is <c>Composition/distribution.json</c> beside the server project.
    /// </summary>
    private static ManifestDistributionTrimmer? Trimmer(IConfiguration configuration, string projectPath) =>
        bool.TryParse(configuration["ModuleRebuild:Build:TrimDistribution"], out var trim) && trim
            ? new ManifestDistributionTrimmer(configuration["ModuleRebuild:Build:DistributionPath"] is { Length: > 0 } path
                ? path
                : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? ".", "Composition", "distribution.json"))
            : null;

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IModuleHealth>(sp => new ModuleRebuildHealth(ManifestDefinition, sp.GetService<IRebuildJobs>()));
        if (configuration["ModuleRebuild:Build:ProjectPath"] is { Length: > 0 } project && configuration["ModuleRebuild:Build:WorkRoot"] is { Length: > 0 } work)
        {
            // Degrades: without the install-set service there is no module set to build, so the producer stays the unconfigured one.
            services.TryAddSingleton<IServerBuildProducer>(sp => sp.GetService<Bazaar.InstalledModules.IInstalledModules>() is { } installed
                ? new DotnetPublishProducer(
                    new DotnetPublishOptions(project, work, configuration["ModuleRebuild:Build:Dotnet"] ?? "dotnet", Version: configuration["ModuleRebuild:Build:Version"] ?? "0.0.0", Timeout: BuildTimeout(configuration)),
                    installed,
                    new SystemProcessRunner(int.TryParse(configuration["ModuleRebuild:Build:OutputMaxKib"], out var kib) && kib >= 1 ? kib : SystemProcessRunner.DefaultOutputMaxKib),
                    Trimmer(configuration, project))
                : new UnconfiguredServerBuildProducer());
        }

        services.TryAddSingleton<IServerBuildProducer, UnconfiguredServerBuildProducer>();
        if (configuration["ModuleRebuild:Apply:Mode"] == "sentinel"
            && configuration["ModuleRebuild:Signer"] == "dev"
            && configuration["ModuleRebuild:RuntimeRoot"] is { Length: > 0 } runtimeRoot
            && configuration["ModuleRebuild:DataRoot"] is { Length: > 0 } dataRoot
            && configuration["ModuleRebuild:DevSignerKeyPath"] is { Length: > 0 } keyPath
            && configuration["ModuleRebuild:DevSignerKeyId"] is { Length: > 0 } keyId)
        {
            // Development signing only. Production custody is the owner's choice and is not wired here.
            services.TryAddSingleton<IServerSlotApply>(sp => new Bazaar.ModuleRebuild.Kodo.SentinelSlotApply(
                new Cdax.Kodo.Sentinel.SlotStager(
                    new Bazaar.ModuleRebuild.Kodo.RuntimeRootReader(runtimeRoot),
                    new Bazaar.ModuleRebuild.Kodo.DirectorySlotWriter(runtimeRoot),
                    new Bazaar.ModuleRebuild.Kodo.DevRuntimeSigner(keyId, keyPath),
                    guard: sp.GetService<Bazaar.InstalledModules.IInstalledModulesGate>() is { } gate ? new GateGuard(gate) : null),
                dataRoot,
                TimeProvider.System));
        }

        if (configuration["ModuleRebuild:Apply:Mode"] == "sentinel"
            && configuration["ModuleRebuild:Signer"] == "identity"
            && configuration["ModuleRebuild:RuntimeRoot"] is { Length: > 0 } identityRuntimeRoot
            && configuration["ModuleRebuild:DataRoot"] is { Length: > 0 } identityDataRoot)
        {
            // Production custody: the private key stays in Identity's signing service (purpose "update"); Kodo's trust root holds the public key
            // under this key id. Degrades to the unconfigured apply when no key service is registered. The key is created by the owner, never here.
            var identityKeyId = configuration["ModuleRebuild:IdentityKeyId"] is { Length: > 0 } id ? id : "identity-update";
            services.TryAddSingleton<IServerSlotApply>(sp => sp.GetService<Cdax.Identity.Signing.ISigningKeyService>() is { } keys
                ? new Bazaar.ModuleRebuild.Kodo.SentinelSlotApply(
                    new Cdax.Kodo.Sentinel.SlotStager(
                        new Bazaar.ModuleRebuild.Kodo.RuntimeRootReader(identityRuntimeRoot),
                        new Bazaar.ModuleRebuild.Kodo.DirectorySlotWriter(identityRuntimeRoot),
                        (Cdax.Kodo.Sentinel.IAsyncRuntimeSigner)new Bazaar.ModuleRebuild.Kodo.IdentityRuntimeSigner(keys, identityKeyId),
                        sp.GetService<Bazaar.InstalledModules.IInstalledModulesGate>() is { } gate ? new GateGuard(gate) : null),
                    identityDataRoot,
                    TimeProvider.System)
                : new UnconfiguredServerSlotApply());
        }

        services.TryAddSingleton<IServerSlotApply, UnconfiguredServerSlotApply>();
        if (configuration["ModuleRebuild:Clients:SourceRoot"] is { Length: > 0 } sourceRoot)
        {
            // Degrades: without the shipped catalogue, the company's identity or its output folder there is nothing to build, so the step stays the unconfigured one.
            services.TryAddSingleton<IClientRebuild>(sp =>
                sp.GetService<Bazaar.InstalledModules.ShippedModules>() is { } shipped
                && sp.GetService<Bazaar.CompanyIdentity.CompanyServerIdentity>() is { } identity
                && sp.GetService<Bazaar.Server.CompanyBuild.CompanyBuildOutputLayout>() is { } layout
                    ? Publishing(sp, layout, configuration, new CompanyBuildClientRebuild(
                        shipped.Manifests,
                        identity,
                        layout,
                        new ClientRebuildOptions(
                            sourceRoot,
                            configuration["ModuleRebuild:Clients:IdentitySourceDirectory"] is { Length: > 0 } identityDir ? identityDir : Path.Combine(sourceRoot, "src", "Bazaar.Client.Core"),
                            ClientTargets(sourceRoot, configuration["ModuleRebuild:Clients:Targets"]),
                            int.TryParse(configuration["ModuleRebuild:Clients:MaxAttempts"], out var attempts) && attempts >= 1 ? attempts : Bazaar.Server.CompanyBuild.CompanyBuildRunner.DefaultMaxAttempts),
                        Bazaar.Server.CompanyBuild.CompanyBuildTargets.PublishStep("Release", Bazaar.Server.CompanyBuild.CompanyBuildProcessLimits.FromConfiguration(configuration).Build)))
                    : new UnconfiguredClientRebuild());
        }

        services.TryAddSingleton<IClientRebuild, UnconfiguredClientRebuild>();
        // Lease and heartbeat (doc 37 section 4a, PROPOSED): the lease must outlive several missed heartbeats, so the heartbeat is at most a third of it.
        var leaseSeconds = int.TryParse(configuration["ModuleRebuild:LeaseSeconds"], out var ls) && ls >= 30 ? ls : 600;
        var beatSeconds = int.TryParse(configuration["ModuleRebuild:HeartbeatSeconds"], out var hs) && hs >= 1 ? Math.Min(hs, leaseSeconds / 3) : Math.Min(60, leaseSeconds / 3);
        services.TryAddSingleton(RebuildLeaseOptions.Default with { LeaseDuration = TimeSpan.FromSeconds(leaseSeconds) });
        services.TryAddSingleton<IRebuildSource>(sp => sp.GetService<IRebuildJobs>() is { } jobs ? new RebuildJobsSource(jobs) : new NoJobsSource());
        services.TryAddSingleton(sp => new ModuleRebuildRunner(
            sp.GetRequiredService<IRebuildSource>(),
            sp.GetRequiredService<IServerBuildProducer>(),
            sp.GetRequiredService<IServerSlotApply>(),
            sp.GetRequiredService<IClientRebuild>(),
            sp.GetService<Bazaar.InstalledModules.IInstalledModulesGate>(),
            configuration["ModuleRebuild:Signer"] == "identity" ? sp.GetService<IRebuildSigningApproval>() ?? new PendingApproval() : null,
            TimeSpan.FromSeconds(beatSeconds)));
        var seconds = int.TryParse(configuration["ModuleRebuild:PollSeconds"], out var s) && s >= 5 ? s : 30;
        var exportPath = configuration["ModuleRebuild:Signer"] == "identity" && configuration["ModuleRebuild:PublicKeyExportPath"] is { Length: > 0 } ep ? ep : null;
        var exportKeyId = configuration["ModuleRebuild:IdentityKeyId"] is { Length: > 0 } ek ? ek : "identity-update";
        services.AddSingleton<IHostedService>(sp => new ModuleRebuildWorker(
            sp.GetRequiredService<ModuleRebuildRunner>(),
            TimeSpan.FromSeconds(seconds),
            exportPath is not null && sp.GetService<Cdax.Identity.Signing.ISigningKeyService>() is { } keys
                ? ct => Bazaar.ModuleRebuild.Kodo.UpdateKeyExport.WriteAsync(keys, exportKeyId, exportPath, ct)
                : null));
    }

    /// <summary>The time limit of the server build, from <c>ModuleRebuild:Build:Timeout</c>: a time span with colons (<c>00:30:00</c>) or whole seconds (<c>1800</c>). 30 minutes when unset, unreadable or below one second.</summary>
    private static TimeSpan BuildTimeout(IConfiguration configuration)
    {
        var text = configuration["ModuleRebuild:Build:Timeout"];
        if (string.IsNullOrWhiteSpace(text))
        {
            return DotnetPublishOptions.DefaultTimeout;
        }

        var parsed = text.Contains(':', StringComparison.Ordinal)
            ? TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var span) ? span : TimeSpan.Zero
            : double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds is >= 0 and < 31_536_000 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
        return parsed >= TimeSpan.FromSeconds(1) ? parsed : DotnetPublishOptions.DefaultTimeout;
    }

    /// <summary>Adds the feed publish after the client build when the update feed module is on; otherwise the build alone.</summary>
    private static IClientRebuild Publishing(IServiceProvider sp, Bazaar.Server.CompanyBuild.CompanyBuildOutputLayout layout, IConfiguration configuration, IClientRebuild build) =>
        sp.GetService<Bazaar.UpdateFeed.IUpdateFeedPublisher>() is { } publisher
            ? new PublishingClientRebuild(
                build,
                publisher,
                layout.CompanyDirectory,
                configuration["ModuleRebuild:Clients:Version"] is { Length: > 0 } version ? version : Bazaar.Contracts.ProductVersion.Informational,
                configuration["ModuleRebuild:Clients:Channel"] is { Length: > 0 } channel ? channel : "Stable")
            : build;

    /// <summary>The client targets named by <c>ModuleRebuild:Clients:Targets</c> (comma list of <c>desktop</c> and <c>android</c>); desktop when unset.</summary>
    private static List<Bazaar.Server.CompanyBuild.Abstractions.CompanyBuildTarget> ClientTargets(string sourceRoot, string? names)
    {
        var wanted = (names ?? "desktop").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var targets = new List<Bazaar.Server.CompanyBuild.Abstractions.CompanyBuildTarget>();
        if (wanted.Contains("desktop", StringComparer.OrdinalIgnoreCase))
        {
            targets.AddRange(Bazaar.Server.CompanyBuild.CompanyBuildTargets.Desktop(sourceRoot));
        }

        if (wanted.Contains("android", StringComparer.OrdinalIgnoreCase))
        {
            targets.Add(Bazaar.Server.CompanyBuild.CompanyBuildTargets.Android(sourceRoot));
        }

        return targets;
    }
}

/// <summary>Lets Kodo's slot apply ask the incident freeze before staging and before the swap.</summary>
/// <summary>With the Identity signer and no approval service registered nothing may sign, so the rebuild waits.</summary>
internal sealed class PendingApproval : IRebuildSigningApproval
{
    public Task<RebuildApproval> RequestAsync(RebuildRequest request, CancellationToken ct = default) => Task.FromResult(RebuildApproval.Pending);
}

internal sealed class GateGuard(Bazaar.InstalledModules.IInstalledModulesGate gate) : Cdax.Kodo.Sentinel.ISlotApplyGuard
{
    public string? Refusal() => gate.Refusal();
}

internal sealed class RebuildJobsSource(IRebuildJobs jobs) : IRebuildSource
{
    public async Task<RebuildRequest?> ClaimNextAsync(CancellationToken ct = default)
    {
        var job = await jobs.ClaimNextAsync(ct).ConfigureAwait(false);
        return job is null ? null : new RebuildRequest(job.BuildId, job.SelectionRevision, job.SelectedModuleIds);
    }

    public Task<bool> CompleteAsync(string buildId, bool succeeded, string? summary, CancellationToken ct = default) =>
        jobs.CompleteAsync(buildId, succeeded, summary, ct);

    public Task<bool> ReleaseAsync(string buildId, string? summary, CancellationToken ct = default) =>
        jobs.ReleaseAsync(buildId, summary, ct);

    public Task<bool> HeartbeatAsync(string buildId, CancellationToken ct = default) =>
        jobs.HeartbeatAsync(buildId, ct);
}

/// <summary>Used when the company build queue is not registered: nothing is ever queued, so the runner stays idle.</summary>
internal sealed class NoJobsSource : IRebuildSource
{
    public Task<RebuildRequest?> ClaimNextAsync(CancellationToken ct = default) => Task.FromResult<RebuildRequest?>(null);

    public Task<bool> CompleteAsync(string buildId, bool succeeded, string? summary, CancellationToken ct = default) => Task.FromResult(false);
}

internal sealed class UnconfiguredServerBuildProducer : IServerBuildProducer
{
    public Task<ServerBuildArtifact> BuildAsync(RebuildRequest request, CancellationToken ct = default) =>
        throw new InvalidOperationException("no server build step is configured");
}

internal sealed class UnconfiguredServerSlotApply : IServerSlotApply
{
    public Task<ServerApplyResult> ApplyAsync(ServerBuildArtifact build, CancellationToken ct = default) =>
        Task.FromResult(new ServerApplyResult(false, "Rejected", "no signer is configured (ModuleRebuild:Signer is none)"));
}

internal sealed class UnconfiguredClientRebuild : IClientRebuild
{
    public Task<ClientRebuildResult> RebuildAsync(RebuildRequest request, CancellationToken ct = default) =>
        Task.FromResult(new ClientRebuildResult(false, "no client publisher is configured"));
}

/// <summary>Polls the job queue. One pass at a time; a pass that throws is skipped and the next one runs.</summary>
internal sealed class ModuleRebuildWorker(ModuleRebuildRunner runner, TimeSpan interval, Func<CancellationToken, Task<bool>>? exportPublicKey = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval);
        var exported = exportPublicKey is null;
        do
        {
            try
            {
                if (!exported)
                {
                    // Public data only; retried each tick until the owner has created the key. Never creates it.
                    exported = await exportPublicKey!(stoppingToken).ConfigureAwait(false);
                }

                await runner.RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The runner ends its own job as failed; a queue outage is retried on the next tick.
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

/// <summary>Health of the module (doc 46 section 10): live and ready while its runner is registered.</summary>
internal sealed class ModuleRebuildHealth(ComponentManifest manifest, IRebuildJobs? jobs = null) : IModuleHealth
{
    public string ModuleId => manifest.Id;

    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } =
        [.. manifest.Soft.Select(d => new DependencyDeclaration(d, DependencyKind.Soft))];

    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    public async ValueTask<HealthResult> ReadinessAsync(CancellationToken ct)
    {
        int expired;
        try
        {
            expired = jobs is null ? 0 : await jobs.CountExpiredLeasesAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthResult.Unknown("the rebuild queue could not be read");
        }

        // A running job with an expired lease means a host stopped mid-rebuild; the next claim reclaims it, but until then it is stuck.
        return expired > 0
            ? new HealthResult(HealthStatus.Warn, "a rebuild's lease expired; the next poll reclaims it", new Dictionary<string, string> { ["expired_leases"] = expired.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            : new HealthResult(HealthStatus.Pass, "runner registered", new Dictionary<string, string>());
    }

    public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct) =>
        ValueTask.FromResult(SelfTestResult.NotImplemented("no self-test yet"));
}
