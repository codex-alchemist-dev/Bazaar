using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.Vms.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmGuestNonce.Tests;

/// <summary>A store that forwards to an inner store and records what the ledger wrote and asked.</summary>
internal sealed class RecordingStore(IGuestNonceStore inner) : IGuestNonceStore
{
    private readonly Lock _gate = new();
    private readonly List<GuestNonceRecord> _upserts = [];
    private int _consumeCalls;

    public IReadOnlyList<GuestNonceRecord> Upserts
    {
        get
        {
            lock (_gate)
            {
                return _upserts.ToArray();
            }
        }
    }

    public int ConsumeCalls
    {
        get
        {
            lock (_gate)
            {
                return _consumeCalls;
            }
        }
    }

    public ValueTask UpsertAsync(GuestNonceRecord record, CancellationToken ct)
    {
        lock (_gate)
        {
            _upserts.Add(record);
        }

        return inner.UpsertAsync(record, ct);
    }

    public ValueTask<bool> TryConsumeAsync(Guid vmId, byte[] hash, DateTimeOffset now, CancellationToken ct)
    {
        lock (_gate)
        {
            _consumeCalls++;
        }

        return inner.TryConsumeAsync(vmId, hash, now, ct);
    }

    public ValueTask<bool> HasPendingAsync(Guid vmId, DateTimeOffset now, CancellationToken ct) =>
        inner.HasPendingAsync(vmId, now, ct);

    public ValueTask DeleteAsync(Guid vmId, CancellationToken ct) => inner.DeleteAsync(vmId, ct);
}

/// <summary>A delivery that remembers every call and runs an optional behaviour instead of writing a file.</summary>
internal sealed class FakeDelivery(string backendKey, Func<VmStartContext, string, CancellationToken, Task>? behaviour = null) : IGuestNonceDelivery
{
    private readonly Lock _gate = new();
    private readonly List<(VmStartContext Vm, string Nonce)> _calls = [];

    public string BackendKey { get; } = backendKey;

    public IReadOnlyList<(VmStartContext Vm, string Nonce)> Calls
    {
        get
        {
            lock (_gate)
            {
                return _calls.ToArray();
            }
        }
    }

    public Task DeliverAsync(VmStartContext vm, string nonce, CancellationToken ct)
    {
        lock (_gate)
        {
            _calls.Add((vm, nonce));
        }

        return behaviour is null ? Task.CompletedTask : behaviour(vm, nonce, ct);
    }
}

/// <summary>One line the code under test logged.</summary>
internal sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

/// <summary>An <see cref="ILogger{T}"/> that keeps every entry so a test can read what was written.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly Lock _gate = new();
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_gate)
        {
            _entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
        }
    }
}

/// <summary>Helpers shared by the tests.</summary>
internal static class NonceTestData
{
    public static VmStartContext Context(Guid vmId, string? backend) =>
        new(vmId, Guid.NewGuid(), $"bazaar-{vmId:N}", backend, VmGuestOs.Linux);

    /// <summary>The SHA-256 of the UTF-8 bytes, the way the ledger stores a presented or issued value.</summary>
    public static byte[] HashOf(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
