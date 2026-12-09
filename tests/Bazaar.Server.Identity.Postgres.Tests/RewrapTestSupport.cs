using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.Generations;
using Bazaar.Server.Identity.Signing;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres.Tests;

/// <summary>Shared pieces of the KEK re-wrap tests: a generation rotation, a crashing store, the audit recorder and the re-wrap job.</summary>
internal static class RewrapTestSupport
{
    public static async Task RotateAsync(FileKekProvider provider, CancellationToken ct)
    {
        var candidate = await provider.CreateCandidateGenerationAsync(ct);
        await provider.ActivateAsync(KekIdGrammar.TryGetGeneration(candidate.KekId, out var generation) ? generation : 0, ct);
    }

    /// <summary>
    /// Applies just the named identity migrations from the server's embedded SQL. The full migration set needs extensions the plain test
    /// PostgreSQL may lack (pgvector, <c>uuidv7()</c>), and these two tables depend on nothing else.
    /// </summary>
    public static async Task ApplyIdentityMigrationsAsync(NpgsqlDataSource dataSource, CancellationToken ct, params string[] names)
    {
        var assembly = typeof(Bazaar.Server.Sql.SqlAssembly).Assembly;
        foreach (var name in names)
        {
            var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith(".identity." + name + ".sql", StringComparison.Ordinal));
            await using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            await using var cmd = dataSource.CreateCommand(await reader.ReadToEndAsync(ct));
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public static KekGenerationMaintenance Job(FileKekProvider provider, IReadOnlyList<IKekRewrapStore> stores, IReadOnlyList<IKekKeyedRewrapStore> keyed, RecordingAudit audit) =>
        new(provider, stores, keyed, audit, () => [], TimeProvider.System, KekGenerationOptions.Default);
}

/// <summary>Wraps a signing key under the host KEK exactly as <c>SigningKeyKekWrapper</c> does (that class lives in the sign-in project, which this test does not reference).</summary>
internal sealed class TestSigningKeyWrapper(IKekProvider kek) : ISigningKeyWrapper
{
    public string KekId => kek.KekId;

    public ValueTask<byte[]> WrapAsync(ReadOnlyMemory<byte> key, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken = default) =>
        kek.WrapAsync(key, associatedData, cancellationToken);

    public ValueTask<byte[]> UnwrapAsync(ReadOnlyMemory<byte> wrappedKey, ReadOnlyMemory<byte> associatedData, CancellationToken cancellationToken = default) =>
        kek.UnwrapAsync(kek.KekId, wrappedKey, associatedData, cancellationToken);
}

internal sealed class RecordingAudit : IKekAuditSink
{
    public List<(string Kind, string Payload)> Records { get; } = [];

    public Task RecordAsync(string kind, string payloadJson, CancellationToken ct)
    {
        Records.Add((kind, payloadJson));
        return Task.CompletedTask;
    }
}

internal sealed class CrashingGuidStore(IKekRewrapStore inner, int? crashAfterReplaces) : IKekRewrapStore
{
    public int? CrashAfterReplaces { get; set; } = crashAfterReplaces;

    public int Replaces { get; private set; }

    public Task<IReadOnlyList<KekWrapRecord>> ListLiveWrapsAsync(Guid? afterId, int limit, CancellationToken ct) => inner.ListLiveWrapsAsync(afterId, limit, ct);

    public async Task<bool> ReplaceWrapAsync(Guid id, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
    {
        if (CrashAfterReplaces is { } limit && Replaces >= limit)
        {
            throw new InvalidOperationException("simulated crash");
        }

        var done = await inner.ReplaceWrapAsync(id, expected, replacement, kekId, ct);
        Replaces++;
        return done;
    }
}

internal sealed class CrashingKeyedStore(IKekKeyedRewrapStore inner, int? crashAfterReplaces) : IKekKeyedRewrapStore
{
    public int? CrashAfterReplaces { get; set; } = crashAfterReplaces;

    public int Replaces { get; private set; }

    public Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct) => inner.ListLiveWrapsAsync(afterKey, limit, ct);

    public async Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct)
    {
        if (CrashAfterReplaces is { } limit && Replaces >= limit)
        {
            throw new InvalidOperationException("simulated crash");
        }

        var done = await inner.ReplaceWrapAsync(key, expected, replacement, kekId, ct);
        Replaces++;
        return done;
    }
}
