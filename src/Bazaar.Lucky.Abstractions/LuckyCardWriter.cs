namespace Bazaar.Lucky;

/// <summary>
/// Creates the Backlog card for an owner-marked idea (docs/design/26-fun-systems.md, section 6). Optional: the sink makes no card
/// when none is bound. The Kanban bridge module (<c>Bazaar.Lucky.Kanban</c>) supplies it.
/// </summary>
public interface ILuckyCardWriter
{
    /// <summary>Creates one card from a stored idea message and returns its id. Throws when the board refuses the card.</summary>
    Task<Guid> CreateCardAsync(Guid projectId, Guid gcId, Guid messageId, string title, CancellationToken ct);
}
