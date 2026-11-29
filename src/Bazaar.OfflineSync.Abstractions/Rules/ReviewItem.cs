namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>A human review item opened by a merge rule (doc 56 section 3, doc 49).</summary>
/// <param name="Kind">Short kind name, for example "kanban-field-conflict".</param>
/// <param name="Target">The object key the write was for.</param>
/// <param name="WriteId">The write that needs a human decision.</param>
/// <param name="BaseVersion">The base version the write named, if any.</param>
/// <param name="ServerVersion">The server version when the decision was made.</param>
/// <param name="Reason">Why a human must decide.</param>
public sealed record ReviewItem(string Kind, string Target, Guid WriteId, string? BaseVersion, string? ServerVersion, string Reason);
