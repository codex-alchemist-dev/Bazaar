namespace Bazaar.Server.DatabaseConnection;

/// <summary>A connection string and what must happen when the holder is done with it. The string is a secret: never log or print it.</summary>
public sealed class HostConnectionLease : IAsyncDisposable
{
    private Func<ValueTask>? _release;

    /// <param name="connectionString">The connection string.</param>
    /// <param name="release">Runs once on dispose, for example to stop a cluster this lease started. Null when the lease owns nothing.</param>
    public HostConnectionLease(string connectionString, Func<ValueTask>? release = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ConnectionString = connectionString;
        _release = release;
    }

    /// <summary>The connection string. A secret.</summary>
    public string ConnectionString { get; }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        var release = Interlocked.Exchange(ref _release, null);
        return release is null ? ValueTask.CompletedTask : release();
    }

    /// <summary>Never shows the connection string.</summary>
    public override string ToString() => nameof(HostConnectionLease);
}
