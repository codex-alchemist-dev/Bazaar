using System.Runtime.CompilerServices;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.ExportFramework.Testing;

/// <summary>Test doubles for the export framework's ports. They live in a test-only project, never in production composition.</summary>
public sealed class ListExportDataSource(IReadOnlyList<ExportRow> rows) : IExportDataSource
{
    /// <summary>Scopes the registry passed on, in call order.</summary>
    public List<ExportScope> Scopes { get; } = [];

    /// <inheritdoc />
    public async IAsyncEnumerable<ExportRow> ReadAsync(string dataset, ExportScope scope, [EnumeratorCancellation] CancellationToken ct)
    {
        Scopes.Add(scope);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            yield return row;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}

/// <summary>An access policy with a fixed answer that counts its calls.</summary>
public sealed class FixedAccessPolicy(bool allow) : IExportAccessPolicy
{
    /// <summary>How often the policy was asked.</summary>
    public int Calls { get; private set; }

    /// <inheritdoc />
    public ValueTask<bool> CanExportAsync(Principal requester, ExportScope scope, CancellationToken ct)
    {
        Calls++;
        return ValueTask.FromResult(allow);
    }
}

/// <summary>An audit log that keeps its entries, or fails every append.</summary>
public sealed class ListAuditLog : IAuditLog
{
    private readonly List<AuditEntry> _entries = [];

    /// <summary>When true every append throws, as an unreachable audit store would.</summary>
    public bool Fail { get; set; }

    /// <summary>The entries appended so far.</summary>
    public IReadOnlyList<AuditEntry> Entries
    {
        get
        {
            lock (_entries)
            {
                return [.. _entries];
            }
        }
    }

    /// <inheritdoc />
    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("audit store down");
        }

        lock (_entries)
        {
            _entries.Add(e);
        }

        return Task.CompletedTask;
    }
}

/// <summary>A signer with a fixed secret: the signature is a keyed hash. Stands in for the Identity Service in tests.</summary>
public sealed class HmacSnapshotSigner(byte[] key) : ISnapshotSigner
{
    /// <inheritdoc />
    public ValueTask<SignatureResult> SignAsync(ReadOnlyMemory<byte> payload, CancellationToken ct) =>
        ValueTask.FromResult(SignatureResult.Success(System.Security.Cryptography.HMACSHA256.HashData(key, payload.Span)));

    /// <inheritdoc />
    public ValueTask<bool> VerifyAsync(ReadOnlyMemory<byte> payload, ReadOnlyMemory<byte> signature, CancellationToken ct) =>
        ValueTask.FromResult(System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Security.Cryptography.HMACSHA256.HashData(key, payload.Span), signature.Span));
}

/// <summary>A clock tests can move.</summary>
public sealed class SettableTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    /// <summary>Moves the clock forward.</summary>
    public void Advance(TimeSpan by) => _now += by;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => _now;
}

/// <summary>A registry over a temporary directory, with every port a test may want to look at.</summary>
public sealed class ExportTestRig : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bazaar-export-test-" + Guid.NewGuid().ToString("N"));

    /// <summary>Builds a rig. The default policy allows everyone; agents are still refused by the registry.</summary>
    public ExportTestRig(
        IEnumerable<IExportProvider> providers,
        IReadOnlyList<ExportRow>? rows = null,
        IExportAccessPolicy? access = null,
        ISnapshotSigner? signer = null,
        ExportFrameworkOptions? options = null,
        TimeProvider? clock = null)
    {
        Files = new DirectoryExportFileStore(_directory);
        Runs = new ProcessExportRunStore();
        Audit = new ListAuditLog();
        Data = new ListExportDataSource(rows ?? []);
        Clock = clock ?? TimeProvider.System;
        Options = options ?? new ExportFrameworkOptions();
        Registry = new ExportRegistry(providers, Runs, Files, Audit, access ?? new FixedAccessPolicy(true), signer, Data, Options, Clock);
    }

    /// <summary>The registry under test.</summary>
    public ExportRegistry Registry { get; }

    /// <summary>The file store.</summary>
    public DirectoryExportFileStore Files { get; }

    /// <summary>The run store.</summary>
    public ProcessExportRunStore Runs { get; }

    /// <summary>The audit log.</summary>
    public ListAuditLog Audit { get; }

    /// <summary>The data source.</summary>
    public ListExportDataSource Data { get; }

    /// <summary>The clock.</summary>
    public TimeProvider Clock { get; }

    /// <summary>The options the registry runs with.</summary>
    public ExportFrameworkOptions Options { get; }

    /// <summary>Reads a stored file of a run as bytes.</summary>
    public async Task<byte[]> ReadAsync(string runId, string path)
    {
        await using var stream = await Files.OpenReadAsync(Guid.Parse(runId), path, CancellationToken.None) ?? throw new FileNotFoundException(path);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
