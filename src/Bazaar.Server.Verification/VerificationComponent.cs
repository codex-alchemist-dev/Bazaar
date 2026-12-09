using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.CodingStore;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Verification.Rules;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Verification;

/// <summary>
/// The server-side verification module (doc 17 "Verification (server-side)", doc 34 "Verification gate"). It owns the one implementation of
/// the gate and of the rule checks, and records a check run for each pull request it verifies. The GitHub trigger is a separate adapter
/// (<c>Bazaar.Server.Verification.GitHub</c>). Where commands run is the <see cref="IProcessRunner"/> another module supplies; with none
/// registered, verification fails closed and records an error.
/// </summary>
public sealed class VerificationComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "verification",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["coding-store", "kanban", "verification-confined"],
        Provides: ["feature:verification"],
        // verification-confined supplies the confined IProcessRunner, so it must register first. The check run store (coding-store) records the verdicts; without it verification stays idle. Kanban receives the verdicts so acceptance
        // criteria can pass (doc 12, Acceptance contract); without it nothing is reported.
        Description: "Server-run verification of pull requests: clean clone, build, rule checks, recorded as check runs.",
        Tags: ["coding", "verification"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = ReadOptions(configuration.GetSection(VerificationOptions.SectionName));
        services.TryAddSingleton(options);
        services.TryAddSingleton<IChangeRules, ChangeRules>();
        services.TryAddSingleton(TimeProvider.System);

        // Only the operator can turn the unconfined runner on; production supplies a confined IProcessRunner instead.
        if (options.AllowUnconfinedRunner)
        {
            services.TryAddSingleton<IProcessRunner, ProcessRunner>();
        }
        else
        {
            services.TryAddSingleton<IProcessRunner, UnavailableProcessRunner>();
        }

        services.TryAddSingleton<IVerificationGate>(sp => new VerificationGate(sp.GetRequiredService<IProcessRunner>(), sp.GetRequiredService<IChangeRules>()));
        // The verifier records its verdicts in the check run store (coding-store, a soft dependency). Without a store it is absent.
        services.TryAddSingletonOrNull<IPullRequestVerifier>(
            "verification",
            "verifier",
            [typeof(ICheckRunStore)],
            sp => new PullRequestVerifier(
                sp.GetRequiredService<IVerificationGate>(),
                sp.GetRequiredService<ICheckRunStore>(),
                sp.GetRequiredService<VerificationOptions>(),
                sp.GetRequiredService<TimeProvider>()));

        // One worker serves as the trigger the forge adapters call and as the background loop that runs the builds. Without a check run
        // store (no database) there is nowhere to record a verdict, so the worker is absent: the trigger ignores events and the loop stays idle.
        services.TryAddSingletonOrNull(
            "verification",
            "worker",
            [typeof(ICheckRunStore)],
            sp => new PullRequestVerificationWorker(
                sp.GetRequiredService<IPullRequestVerifier>(),
                sp.GetRequiredService<ICheckRunStore>(),
                sp.GetRequiredService<VerificationOptions>(),
                sp.GetRequiredService<ILogger<PullRequestVerificationWorker>>(),
                sp.GetService<IVerificationCloneAuth>(),
                sp.GetService<IAcceptanceVerdictSink>()));
        services.TryAddSingleton<IPullRequestVerificationTrigger>(sp =>
            (IPullRequestVerificationTrigger?)sp.GetService<PullRequestVerificationWorker>() ?? new IdleVerification());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, VerificationHostedService>());
    }

    // Read by hand rather than bound: this assembly is AOT-compatible and binding is not.
    private static VerificationOptions ReadOptions(IConfigurationSection section)
    {
        var options = new VerificationOptions();
        if (section["WorkRoot"] is { Length: > 0 } root)
        {
            options.WorkRoot = root;
        }

        if (section["BuildExecutable"] is { Length: > 0 } exe)
        {
            options.BuildExecutable = exe;
        }

        var args = section.GetSection("BuildArguments").GetChildren().Select(c => c.Value).OfType<string>().ToList();
        if (args.Count > 0)
        {
            options.BuildArguments = args;
        }

        if (TimeSpan.TryParse(section["BuildTimeout"], System.Globalization.CultureInfo.InvariantCulture, out var timeout) && timeout > TimeSpan.Zero)
        {
            options.BuildTimeout = timeout;
        }

        options.AllowUnconfinedRunner = bool.TryParse(section["AllowUnconfinedRunner"], out var allow) && allow;
        options.Enabled = !bool.TryParse(section["Enabled"], out var enabled) || enabled;
        return options;
    }
}

/// <summary>Registered when no confined runner exists: every command is refused, so the gate throws and the run is recorded as an error.</summary>
internal sealed class UnavailableProcessRunner : IProcessRunner
{
    public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, IReadOnlyDictionary<string, string>? environment = null, CancellationToken ct = default) =>
        throw new InvalidOperationException("No confined command runner is registered for verification and Bazaar:Verification:AllowUnconfinedRunner is off.");
}

/// <summary>Runs the verification worker's loop, or stays idle when there is no check run store.</summary>
internal sealed class VerificationHostedService(IServiceProvider services) : IHostedService
{
    private PullRequestVerificationWorker? _worker;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _worker = services.GetService<PullRequestVerificationWorker>();
        return _worker?.StartAsync(cancellationToken) ?? Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => _worker?.StopAsync(cancellationToken) ?? Task.CompletedTask;
}

/// <summary>Stands in when there is no check run store: it accepts triggers and does nothing.</summary>
internal sealed class IdleVerification : IPullRequestVerificationTrigger
{
    public Task TriggerAsync(PullRequestEvent pullRequest, CancellationToken ct = default) => Task.CompletedTask;
}
