using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Erasure.Abstractions;

/// <summary>The action name and args hash the owner's device signs to erase one person (doc 32 section 5a, doc 32 section 9).</summary>
public static class ErasureArgs
{
    /// <summary>Action name in the shared owner payload.</summary>
    public const string EraseAction = "erasure.erase";

    /// <summary>SHA-256 over the person id (lower-case, hyphenated), length-prefixed like the legal hold hashes.</summary>
    public static byte[] EraseHash(Guid personId)
    {
        var text = personId.ToString("D");
        return SHA256.HashData(Encoding.UTF8.GetBytes(text.Length + ":" + text + ";"));
    }
}

/// <summary>What the tombstone step did for one person.</summary>
/// <param name="Appended">Group chats that got a tombstone event now, or already had one from an earlier run.</param>
/// <param name="Skipped">Group chats that could not take an event (archived, for example). A repeat run does not help these.</param>
public sealed record ErasureTombstoneResult(int Appended, int Skipped);

/// <summary>
/// Appends the <c>system</c> tombstone event to every group chat the person wrote in, after their key is destroyed (doc 01 "Personal
/// data and erasure", C01). The GC module implements it, because the GC log is the only way events enter a GC. A repeat run for the
/// same person appends nothing new.
/// </summary>
public interface IErasureTombstoneWriter
{
    /// <summary>Appends the tombstones. Throws when the log cannot be read or written; the coordinator records that in the report.</summary>
    Task<ErasureTombstoneResult> AppendAsync(Guid personId, CancellationToken ct = default);
}

/// <summary>Why an owner-approved erasure request was refused. A refusal erases nothing.</summary>
public enum ErasureRefusal
{
    /// <summary>No approval, or its action, signer or args do not match this person.</summary>
    NotApproved,

    /// <summary>The shared verifier refused the signature (key, owner, expiry or replayed nonce).</summary>
    SignatureRefused,

    /// <summary>The person id is not usable.</summary>
    Invalid,
}

/// <summary>The owner's signed approval of one erasure, in the shared owner payload shape.</summary>
public sealed record OwnerErasureApproval(Bazaar.Approvals.OwnerPayload Payload, byte[] Signature);

/// <summary>Result of an owner-approved erasure request: the refusal, or the run's report.</summary>
public readonly record struct ErasureRequestOutcome(ErasureRefusal? Refusal, ErasureReport? Report)
{
    public static ErasureRequestOutcome Refused(ErasureRefusal refusal) => new(refusal, null);

    public static ErasureRequestOutcome Ran(ErasureReport report) => new(null, report);
}

/// <summary>The only route to an erasure: the owner's device-key signature over <see cref="ErasureArgs.EraseAction"/> for this person.</summary>
public interface IOwnerErasureService
{
    /// <summary>Verifies the approval, then runs the erasure. A refused approval touches nothing.</summary>
    Task<ErasureRequestOutcome> EraseAsync(Guid owner, Guid personId, OwnerErasureApproval? approval, CancellationToken ct = default);
}
