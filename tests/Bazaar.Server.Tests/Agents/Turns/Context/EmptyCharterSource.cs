using Bazaar.Server.Souls;

namespace Bazaar.Server.Tests.Agents.Turns.Context;

/// <summary>Test double: an agent whose Soul has no charter text.</summary>
internal sealed class EmptyCharterSource : ISoulCharterSource
{
    public ValueTask<string?> ReadCharterAsync(Guid agentId, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);
}
