using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.StatusIncidents;

/// <summary>The default capability checker: no binding means nobody holds a capability (fail closed). The host binds the roles module.</summary>
public sealed class DenyAllCapabilityChecker : IStatusCapabilityChecker
{
    public ValueTask<bool> HasAsync(Principal actor, string capability, CancellationToken ct) => ValueTask.FromResult(false);
}

/// <summary>The default approval gate: no doc 15 binding, so nothing is approved (fail closed).</summary>
public sealed class DenyAllPublishApprovalGate : IPublishApprovalGate
{
    public ValueTask<PublishApprovalDecision> RequestAsync(PublishApprovalRequest request, CancellationToken ct) =>
        ValueTask.FromResult(new PublishApprovalDecision(ApprovalOutcome.Denied, null));
}

/// <summary>The shipped defaults of every <c>statusincidents.*</c> row, until the host binds the settings registry.</summary>
public sealed class DefaultStatusOptionsProvider : IStatusOptionsProvider
{
    public StatusIncidentsOptions Current { get; } = new();
}

/// <summary>The four generic component rows shipped by default (doc 77 section 8.1). The operator renames or replaces them.</summary>
public static class DefaultStatusComponents
{
    public static IReadOnlyList<StatusComponent> All { get; } =
    [
        new("core-service", "Core service", 1),
        new("messaging", "Messaging", 2),
        new("automation", "Automation", 3),
        new("connectivity", "Connectivity", 4),
    ];
}
