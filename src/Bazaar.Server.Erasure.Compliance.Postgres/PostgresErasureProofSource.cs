using Bazaar.Erasure;
using Bazaar.Server.Compliance;
using Npgsql;

namespace Bazaar.Server.Erasure.Compliance.Postgres;

/// <summary>
/// Summarises erasure proofs for compliance reports (doc 48 sections 9 and 12): counts the <c>erasure.proof</c> audit rows in the range,
/// and how many carry a signature that verifies against the signer's key. Counts only: no payload, subject reference, key id or
/// signature leaves this class. With no signer composed nothing can be verified, so <see cref="ErasureProofSummary.ProofsVerified"/> is
/// zero (fail closed). Read-only: it needs SELECT on <c>audit_log</c>.
/// </summary>
public sealed class PostgresErasureProofSource(NpgsqlDataSource dataSource, IErasureProofSigner? signer = null) : IErasureProofSource
{
    /// <inheritdoc />
    public async Task<ErasureProofSummary> SummariseAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken ct = default)
    {
        if (until < from)
            throw new ArgumentException("The range end must not be before its start.", nameof(until));

        await using var cmd = dataSource.CreateCommand("SELECT payload::text FROM audit_log WHERE kind = $1 AND ts >= $2 AND ts < $3");
        cmd.Parameters.Add(new NpgsqlParameter<string> { TypedValue = ErasureProofDocument.Kind });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = from.ToUniversalTime() });
        cmd.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = until.ToUniversalTime() });

        var proofs = 0;
        var verified = 0;
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            proofs++;
            if (signer is not null
                && ErasureProofDocument.TryRead(reader.GetString(0), out var proof, out var signature)
                && await VerifiesAsync(proof!, signature!, signer, ct).ConfigureAwait(false))
            {
                verified++;
            }
        }

        return new ErasureProofSummary(proofs, verified);
    }

    // A signer that throws counts as not verified (fail closed): the summary reports a smaller verified count, never a larger one.
    private static async Task<bool> VerifiesAsync(ErasureProof proof, byte[] signature, IErasureProofSigner signer, CancellationToken ct)
    {
        try
        {
            return await ErasureProofVerifier.VerifyAsync(proof, signature, signer, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }
}
