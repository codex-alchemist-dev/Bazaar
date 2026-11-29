namespace Bazaar.Server.ThinkingGc;

/// <summary>A fixed answer, for the configured default and for tests.</summary>
public sealed class StaticThinkingPointerPolicy(bool enabled) : IThinkingPointerPolicy
{
    /// <inheritdoc />
    public ValueTask<bool> IsEnabledAsync(CancellationToken cancellationToken) => ValueTask.FromResult(enabled);
}
