using Bazaar.Server.Modules.Health;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// Host-level options for the built-in mail server (configuration section <see cref="SectionName"/>). Owner approval for a
/// non-loopback bind lives here, not in the settings store, mirroring the status listener (<c>Bazaar:Host:Status:OwnerApprovedWideBind</c>):
/// only the owner's Tier 2 approval may set it.
/// </summary>
public sealed class BuiltInMailHostOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Mail:BuiltIn";

    /// <summary>Owner approval for a non-loopback bind. False by default, so only loopback is accepted.</summary>
    public bool OwnerApprovedWideBind { get; set; }
}

/// <summary>Where the listeners stand.</summary>
public enum BuiltInMailStatus
{
    /// <summary>Not started yet, or mail is off or another back end is chosen. Healthy: nothing is expected to run.</summary>
    Inactive,

    /// <summary>Both listeners are up.</summary>
    Running,

    /// <summary>The built-in server is the chosen back end but no usable TLS certificate is available, so nothing listens.</summary>
    NoCertificate,

    /// <summary>The bind setting is not loopback and the owner has not approved a wide bind, so nothing listens.</summary>
    WideBindNotApproved,

    /// <summary>The built-in server is the chosen back end but the listeners could not start (no mailbox store, port in use, ...).</summary>
    Failed,
}

/// <summary>The shared status the hosted service writes and the health contract reads. Holds a fixed reason, never a secret or an address.</summary>
public sealed class BuiltInMailState
{
    private readonly Lock _gate = new();
    private (BuiltInMailStatus Status, string Reason) _current = (BuiltInMailStatus.Inactive, "not started");

    /// <summary>The current status.</summary>
    public (BuiltInMailStatus Status, string Reason) Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    internal void Set(BuiltInMailStatus status, string reason)
    {
        lock (_gate)
        {
            _current = (status, reason);
        }
    }
}

/// <summary>
/// The module health contract (doc 46 section 10). Inactive is healthy because nothing is expected to run. When the built-in server
/// is the chosen back end, anything but Running is Failing, so a missing certificate shows as unhealthy and not as a silent no-op.
/// Every probe is local state: no I/O.
/// </summary>
public sealed class BuiltInMailHealth(BuiltInMailState state, TimeProvider clock) : IModuleHealthContract
{
    /// <summary>The module id, as in the manifest.</summary>
    public const string Id = "mail-builtin";

    /// <inheritdoc />
    public string ModuleId => Id;

    /// <inheritdoc />
    public ValueTask<ModuleHealthCheck> LivenessAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ModuleHealthCheck(ModuleHealthStatus.Healthy, "alive", clock.GetUtcNow()));

    /// <inheritdoc />
    public ValueTask<ModuleHealthCheck> ReadinessAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Check());

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ModuleDependencyHealth>> DependenciesAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<ModuleDependencyHealth>>([]);

    /// <inheritdoc />
    public ValueTask<ModuleHealthCheck> SelfTestAsync(ModuleSelfTestScope scope, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Check());

    private ModuleHealthCheck Check()
    {
        var (status, reason) = state.Current;
        var health = status is BuiltInMailStatus.Inactive or BuiltInMailStatus.Running ? ModuleHealthStatus.Healthy : ModuleHealthStatus.Failing;
        return new ModuleHealthCheck(health, $"{status}: {reason}", clock.GetUtcNow());
    }
}
