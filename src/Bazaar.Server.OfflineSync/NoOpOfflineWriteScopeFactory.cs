using Bazaar.OfflineSync;

namespace Bazaar.Server.OfflineSync;

/// <summary>The default scope factory: no transaction, nothing to serialize. For the in-memory store only.</summary>
public sealed class NoOpOfflineWriteScopeFactory : IOfflineWriteScopeFactory
{
    /// <inheritdoc />
    public IOfflineWriteScope Begin(OfflineWrite write) => NoOpScope.Instance;

    private sealed class NoOpScope : IOfflineWriteScope
    {
        public static readonly NoOpScope Instance = new();

        public ValueTask CommitAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
