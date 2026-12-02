namespace Bazaar.Server.Backup.RestoreVerification;

/// <summary>
/// The steps of a restore, in the order that makes verification meaningful (doc 76 section 10.1, Resibo disaster recovery): content-addressed
/// objects (blobs, the Vault repository) first, then the database, then verify. Verifying before both are back reports false orphans,
/// because "every referenced object exists" fails against an empty object store whatever the backups hold.
/// </summary>
public enum RestoreStep
{
    /// <summary>Blobs and the Vault repository are restored.</summary>
    Objects,

    /// <summary>The database is restored (base backup plus point-in-time recovery).</summary>
    Database,

    /// <summary>The restored state is verified.</summary>
    Verify,
}

/// <summary>Checks the order in which restore steps ran.</summary>
public static class RestoreOrder
{
    /// <summary>The reason code when no object restore came before the database restore and the verification.</summary>
    public const string ObjectsNotRestoredFirst = "objects_not_restored_first";

    /// <summary>The reason code when the database was not restored before the verification.</summary>
    public const string DatabaseNotRestored = "database_not_restored";

    /// <summary>The reason code when verification did not run last.</summary>
    public const string VerifyNotLast = "verify_not_last";

    /// <summary>
    /// Returns null when <paramref name="stepsRun"/> holds <see cref="RestoreStep.Objects"/>, then <see cref="RestoreStep.Database"/>, then
    /// <see cref="RestoreStep.Verify"/> as its last step, otherwise the reason code. A missing step is a violation: a verification that
    /// skipped a restore is never clean.
    /// </summary>
    public static string? Violation(IReadOnlyList<RestoreStep> stepsRun)
    {
        ArgumentNullException.ThrowIfNull(stepsRun);
        var objects = IndexOf(stepsRun, RestoreStep.Objects);
        var database = IndexOf(stepsRun, RestoreStep.Database);
        var verify = IndexOf(stepsRun, RestoreStep.Verify);
        if (objects < 0 || (database >= 0 && database < objects))
        {
            return ObjectsNotRestoredFirst;
        }

        if (database < 0)
        {
            return DatabaseNotRestored;
        }

        return verify < 0 || verify != stepsRun.Count - 1 || verify < database ? VerifyNotLast : null;
    }

    private static int IndexOf(IReadOnlyList<RestoreStep> steps, RestoreStep step)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i] == step)
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>An object whose recomputed hash is not its address.</summary>
/// <param name="Address">The content address the object is stored under (the hash it should have).</param>
/// <param name="ActualHash">The hash of what is stored now.</param>
public sealed record HashMismatch(string Address, string ActualHash);

/// <summary>
/// The verification report (doc 76 section 10.1). Each list implies a different repair, so they are kept apart. <see cref="Clean"/> is true
/// only when every list is empty, the steps ran in the right order and both sources could be read.
/// </summary>
/// <param name="StepsRun">The restore steps that ran, in order.</param>
/// <param name="OrphanedLogicalIds">References with no mapping to an object: logical ids that point nowhere.</param>
/// <param name="MissingObjects">Addresses a reference maps to, or a listing names, whose file is missing or unreadable.</param>
/// <param name="UnreferencedObjects">Objects no reference points at.</param>
/// <param name="HashMismatches">Objects whose recomputed hash differs from their address (verified against what is stored now).</param>
/// <param name="ObjectsChecked">How many objects were hashed.</param>
/// <param name="ReferencesChecked">How many references were read.</param>
/// <param name="At">When the verification ran.</param>
/// <param name="NotCleanReason">A reason code when the run could not be trusted (order violation, source unavailable); null otherwise.</param>
public sealed record RestoreVerificationReport(
    IReadOnlyList<RestoreStep> StepsRun,
    IReadOnlyList<string> OrphanedLogicalIds,
    IReadOnlyList<string> MissingObjects,
    IReadOnlyList<string> UnreferencedObjects,
    IReadOnlyList<HashMismatch> HashMismatches,
    int ObjectsChecked,
    int ReferencesChecked,
    DateTimeOffset At,
    string? NotCleanReason = null)
{
    /// <summary>True only when no list has an entry and nothing makes the run untrustworthy.</summary>
    public bool Clean =>
        NotCleanReason is null
        && OrphanedLogicalIds.Count == 0
        && MissingObjects.Count == 0
        && UnreferencedObjects.Count == 0
        && HashMismatches.Count == 0;

    /// <summary>How many findings there are in all lists.</summary>
    public int FindingCount => OrphanedLogicalIds.Count + MissingObjects.Count + UnreferencedObjects.Count + HashMismatches.Count;
}
