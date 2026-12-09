using Bazaar.Server.Enforcement;

namespace Bazaar.Server.Verification.Confined;

/// <summary>One command for a confined launcher (doc 17 "Confined runner").</summary>
/// <param name="Executable">The program. A bare name is looked up on the launcher's own search path, never the host's.</param>
/// <param name="Arguments">Arguments, one per element. The launcher quotes them.</param>
/// <param name="WorkingDirectory">The one directory the command may write to.</param>
/// <param name="Timeout">Longest the command may run. The launcher kills the whole process tree at the limit.</param>
/// <param name="Environment">Extra environment variables, or null. The runner passes them only when the operator allowed a caller environment.</param>
public sealed record ConfinedCommand(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, TimeSpan Timeout, IReadOnlyDictionary<string, string>? Environment = null);

/// <summary>
/// The OS-specific half of the confined runner (doc 17 "Confined runner", doc 48 section 2.1 "Command runner profile"). A launcher
/// runs one command at a time, confined, and reports how completely it confines (<see cref="GetEnforcementReport"/>). It reports
/// <see cref="Tested"/> only after its own start-up probes passed on this host, and a launcher that is not tested never runs anything.
/// </summary>
public interface IConfinedCommandLauncher
{
    /// <summary>The provider's kind name, recorded in the enforcement report (for example <c>windows_confined_user</c>).</summary>
    string ProviderKind { get; }

    /// <summary>True only when the start-up probes proved the confinement on this host (doc 48 section 2.1 <c>Tested</c>).</summary>
    bool Tested { get; }

    /// <summary>Why <see cref="Tested"/> is false, or null when it is true. Never carries a secret.</summary>
    string? UntestedReason { get; }

    /// <summary>True when the launcher allows a network path (a host proxy port), so the egress restrictions apply to the start rule.</summary>
    bool NetworkEnabled { get; }

    /// <summary>The enforcement report for one instance kind, built from what the start-up probes proved. All <see cref="EnforcementLevel.None"/> when untested.</summary>
    EnforcementReport GetEnforcementReport(string instanceKind);

    /// <summary>
    /// Runs the command confined and waits for it. The exit code is the one the launcher observed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The launcher is not tested, or the confined start failed. A failed start is never reported as a command result.</exception>
    Task<ProcessResult> RunAsync(ConfinedCommand command, CancellationToken ct = default);
}
