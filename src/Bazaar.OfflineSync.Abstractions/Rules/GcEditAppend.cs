namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>The result of appending an edit version.</summary>
/// <param name="Sequence">Server sequence assigned to the new version.</param>
/// <param name="ConcurrentWithExisting">True when another edit version already had the same base version.</param>
public readonly record struct GcEditAppend(long Sequence, bool ConcurrentWithExisting);
