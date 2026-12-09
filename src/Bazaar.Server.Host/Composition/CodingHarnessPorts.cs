using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingGit.GitHub;
using Bazaar.Server.CodingPermissions.Git;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.CodingRunner.Handlers;
using Bazaar.Server.Identity;
using Bazaar.Server.Subagents;
using Bazaar.Server.WebAdmin;
using Cdax.Status;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// The ports the harness needs from the host when <c>Coding:Harness:Enabled</c> is true, and the check that they are bound (a missing one degrades the harness; it never stops the host).
/// These are the ports whose real source does not exist in the repo yet, so the harness cannot run without a host binding.
/// The check looks for a registration of each type; it does not resolve them.
/// </summary>
public static class CodingHarnessPorts
{
    /// <summary>The required ports, in check order.</summary>
    public static IReadOnlyList<Type> Required { get; } =
    [
        typeof(ICodingRepoDirectory),
        typeof(IWorkShareLayout),
        typeof(ISubagentWorktreeAllocator),
        typeof(IAgentGitIdentity),
        typeof(IRuntimeSubagentParentDirectory),
        typeof(IAgentStateReader),
        typeof(IPushSessionRecords),
        typeof(IWorktreeFilesSource),
        typeof(ICodingToolHostContext),
    ];

    /// <summary>Names the required ports with no registration, in check order. Empty when the harness is fully bound.</summary>
    public static IReadOnlyList<string> Unbound(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return [.. Required.Where(port => !services.Any(descriptor => descriptor.ServiceType == port)).Select(port => port.Name)];
    }
}

/// <summary>
/// What the start-up check found (doc 17, start-up check). When the harness is enabled but a port is unbound it is not active:
/// the host still starts, the harness stays inert, and <see cref="Reason"/> says which ports are missing.
/// </summary>
public sealed class CodingHarnessAvailability
{
    private IReadOnlyList<string> _unbound = [];
    private bool _checked;

    /// <summary>True once the check ran and every required port was bound.</summary>
    public bool Active => _checked && _unbound.Count == 0;

    /// <summary>True once the start-up check has run.</summary>
    public bool Checked => _checked;

    /// <summary>The unbound port names; empty when active or not yet checked.</summary>
    public IReadOnlyList<string> Unbound => _unbound;

    /// <summary>The health text when the harness is disabled by an unbound port; null otherwise.</summary>
    public string? Reason => _unbound.Count == 0
        ? null
        : "coding harness disabled: Coding:Harness:Enabled is true but unbound ports: " + string.Join(", ", _unbound)
            + ". Bind them in the host, or set Coding:Harness:Enabled to false.";

    internal void Record(IReadOnlyList<string> unbound)
    {
        _unbound = unbound;
        _checked = true;
    }
}

/// <summary>One admin health entry for the harness: healthy when active, degraded (never failing) naming the unbound ports.</summary>
internal sealed class CodingHarnessHealthSource(CodingHarnessAvailability availability) : IAdminHealthSource
{
    /// <summary>The check name on the admin health view.</summary>
    public const string Name = "coding-harness";

    /// <inheritdoc />
    public Task<IReadOnlyList<HealthCheck>> GetAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<HealthCheck>>(
        [
            availability.Reason is { } reason
                ? new HealthCheck(Name, HealthState.Degraded, reason)
                : new HealthCheck(Name, HealthState.Healthy, null),
        ]);
}

/// <summary>
/// Runs at host start and records which required ports are unbound. It never throws (degrade, not fail; owner, 2026-12-06): the
/// host starts, the harness stays disabled, a warning is logged and the health entry says why.
/// </summary>
internal sealed partial class CodingHarnessStartupCheck(
    IServiceCollection services,
    CodingHarnessAvailability availability,
    ILogger<CodingHarnessStartupCheck>? logger = null) : IHostedService
{
    private readonly IServiceCollection _services = services;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        availability.Record(CodingHarnessPorts.Unbound(_services));
        if (availability.Reason is { } reason)
        {
            if (logger is not null)
            {
                LogDisabled(logger, reason);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Reason}")]
    private static partial void LogDisabled(ILogger logger, string reason);
}
