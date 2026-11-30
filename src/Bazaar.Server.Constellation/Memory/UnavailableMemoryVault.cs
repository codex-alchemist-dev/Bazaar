using Bazaar.Degradation;
using Bazaar.Server.Constellation.Memory.Retrieval;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Vault.Access;

namespace Bazaar.Server.Constellation.Memory.Tools;

/// <summary>
/// The memory vault used while the git service or the Vault writer is not installed (docs/design/BAZAAR-COMPONENTS.md section 4.3).
/// Searches find nothing. Anything that would say a note is absent or write one throws <see cref="PartUnavailableException"/>, so a
/// caller never reads "no such note" from a part that is simply not there.
/// </summary>
internal sealed class UnavailableMemoryVault(DegradedPart part) : IMemoryVault
{
    /// <inheritdoc />
    public Task<string?> ReadNoteAsync(VaultPath path, CancellationToken ct) => Unavailable<string?>();

    /// <inheritdoc />
    public Task<IReadOnlyList<VaultPath>> ListAsync(string areaPrefix, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<VaultPath>>([]);

    /// <inheritdoc />
    public Task<IReadOnlyList<RankedHit>> SearchLexicalAsync(string queryText, string areaPrefix, int maxCandidates, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RankedHit>>([]);

    /// <inheritdoc />
    public Task<VaultPath?> FindNoteByIdAsync(string noteId, CancellationToken ct) => Unavailable<VaultPath?>();

    /// <inheritdoc />
    public Task<MemoryCommitResult> CommitAsync(MemoryBatch batch, CancellationToken ct) => Unavailable<MemoryCommitResult>();

    private Task<T> Unavailable<T>() => Task.FromException<T>(new PartUnavailableException(part));
}
