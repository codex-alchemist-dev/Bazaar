using System.Collections.ObjectModel;
using Bazaar.Server.Enforcement;

namespace Bazaar.Server.Verification.Confined;

/// <summary>
/// The confined <see cref="IProcessRunner"/> (doc 17 "Confined runner", PROPOSED). It runs each command through an
/// <see cref="IConfinedCommandLauncher"/> and fails closed: a launcher that is not tested, a start rule that refuses, or a caller
/// environment the options do not allow throws, and the runner never falls back to an unconfined run by itself (the only
/// opt-out is the operator's <c>AllowUnconfinedRunner</c>, which this module does not register against). The exit code in the result is
/// the one the launcher observed.
/// </summary>
public sealed class ConfinedProcessRunner(IConfinedCommandLauncher launcher, ConfinedRunnerOptions options) : IProcessRunner, IConfinedRunnerReport
{
    private readonly IConfinedCommandLauncher _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
    private readonly ConfinedRunnerOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <inheritdoc />
    public EnforcementReport GetReport() => _launcher.GetEnforcementReport(ConfinedRunnerOptions.InstanceKind);

    /// <inheritdoc />
    public async Task<ProcessResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan timeout,
        IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);

        if (environment is { Count: > 0 } && !_options.AllowCallerEnvironment)
        {
            throw new InvalidOperationException(
                "The confined runner refuses a caller-supplied environment: secrets never enter the process environment (doc 17, C05). Set Bazaar:Verification:Confined:AllowCallerEnvironment only for non-secret values.");
        }

        if (!_launcher.Tested)
        {
            throw new InvalidOperationException(
                $"The confined runner is not available: {_launcher.ProviderKind} is not tested on this host ({_launcher.UntestedReason ?? "no reason given"}). It never falls back to an unconfined run.");
        }

        var decision = EnforcementStartRule.Evaluate(
            GetReport(),
            new InstanceUse(_launcher.NetworkEnabled, HasMounts: false),
            new ReadOnlyDictionary<EnforcedRestriction, EnforcementMode>(new Dictionary<EnforcedRestriction, EnforcementMode>(_options.EnforcementModes)));
        if (!decision.Allowed)
        {
            throw new InvalidOperationException(
                "The confined runner refused to start: " + string.Join("; ", decision.Refusals.Select(r => $"{r.Restriction} is {r.Level}: {r.Text}")));
        }

        return await _launcher.RunAsync(new ConfinedCommand(executable, arguments, workingDirectory, timeout, environment), ct).ConfigureAwait(false);
    }
}

/// <summary>What the runner enforced, per restriction (doc 48 section 2.1). A verdict that records how confined its build was reads it from here.</summary>
public interface IConfinedRunnerReport
{
    /// <summary>The enforcement report of the launcher behind the runner.</summary>
    EnforcementReport GetReport();
}
