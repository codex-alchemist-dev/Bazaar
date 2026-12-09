namespace Bazaar.Server.Identity.Kek;

/// <summary>Where a generation of a versioned KEK stands.</summary>
public enum KekGenerationState
{
    /// <summary>The generation <see cref="IKekProvider.KekId"/> names and <see cref="IKekProvider.WrapAsync"/> uses. Exactly one.</summary>
    Active,

    /// <summary>Created and openable by id, not used for new wraps. At most one; it ends by activation or by discard.</summary>
    Candidate,

    /// <summary>Was active, still opens its old wraps until it is deleted (retention, then no wrap names it).</summary>
    Retained,
}

/// <summary>One generation of a versioned KEK. Never carries key material.</summary>
/// <param name="Generation">1 for the first key (every pre-generation id), 2 or more for later ones.</param>
/// <param name="KekId">The id stored beside wraps made under this generation (<see cref="KekIdGrammar"/>).</param>
/// <param name="State">Active, candidate or retained.</param>
/// <param name="CreatedAt">When the generation was created; the first generation's time is unknown and reads as the keyset's start.</param>
/// <param name="RetiredAt">When it stopped being active, for a retained generation; otherwise null. A generation retired by an unknown time is not deletable.</param>
public sealed record KekGenerationInfo(int Generation, string KekId, KekGenerationState State, DateTimeOffset? CreatedAt, DateTimeOffset? RetiredAt);

/// <summary>
/// A KEK provider that holds a keyset (doc 14, "Versioned KEK ids, rotation within one kind", PROPOSED): one active generation plus retained and
/// candidate generations, all opened by id. It is additive: <see cref="IKekProvider"/> is unchanged, and a provider that does not implement this keeps the
/// old one-id-per-kind behaviour. <see cref="IKekProvider.KekId"/> is the active generation's id and moves when <see cref="ActivateAsync"/> runs.
/// The pointer to the active generation changes in one atomic step (a crash leaves the old or the new one, never none).
/// </summary>
public interface IVersionedKekProvider : IKekProvider
{
    /// <summary>The id every generation of this provider shares apart from its <c>.g&lt;N&gt;</c> suffix (generation 1's id).</summary>
    string BaseKekId { get; }

    /// <summary>True when new generations can be created (a keyset store is attached). False for an in-memory single key.</summary>
    bool CanCreateGenerations { get; }

    /// <summary>The generation <see cref="IKekProvider.KekId"/> names.</summary>
    int ActiveGeneration { get; }

    /// <summary>Every generation held, in generation order.</summary>
    IReadOnlyList<KekGenerationInfo> Generations { get; }

    /// <summary>The non-active generations that still open wraps (state <see cref="KekGenerationState.Retained"/>), in generation order.</summary>
    IReadOnlyList<int> RetainedGenerations { get; }

    /// <summary>
    /// A provider view of one generation: its <see cref="IKekProvider.KekId"/> is that generation's id, <c>WrapAsync</c> wraps under it (also while it is a
    /// candidate) and <c>UnwrapAsync</c> opens only wraps that name it. Used by the re-wrap, which moves wraps from one generation to another.
    /// </summary>
    /// <exception cref="KekUnwrapException">This provider does not hold that generation.</exception>
    IKekProvider GetGeneration(int generation);

    /// <summary>
    /// Creates generation N+1 (N is the highest number ever used, so a number is never reused) as a candidate: openable by id, not active, stored durably
    /// before this returns. Returns its view. Fails when a candidate already exists or <see cref="CanCreateGenerations"/> is false.
    /// </summary>
    ValueTask<IKekProvider> CreateCandidateGenerationAsync(CancellationToken cancellationToken);

    /// <summary>Makes the candidate the active generation in one atomic step; the old active one becomes retained, with its retirement time. Fails for a generation that is not the candidate.</summary>
    ValueTask ActivateAsync(int generation, CancellationToken cancellationToken);

    /// <summary>Drops a candidate that was never activated and destroys its key. Fails for a generation that is not the candidate.</summary>
    ValueTask DiscardCandidateAsync(int generation, CancellationToken cancellationToken);

    /// <summary>
    /// Destroys a retained generation's key. This is the raw step: it does not know the retention period or which wraps still name the generation; the
    /// checked and audited path is <c>KekGenerationRetirement</c>. Fails for the active generation, the candidate, and for generation 1 (its key is the
    /// anchor key file, which this change never rewrites).
    /// </summary>
    ValueTask DeleteRetiredAsync(int generation, CancellationToken cancellationToken);
}
