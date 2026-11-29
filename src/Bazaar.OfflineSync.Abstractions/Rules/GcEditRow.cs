namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>One stored edit version of a GC message.</summary>
/// <param name="WriteId">The write that created the version.</param>
/// <param name="BaseVersion">The version the edit was made against.</param>
/// <param name="Sequence">Server sequence of the version; the highest is current.</param>
/// <param name="Payload">The edited message payload.</param>
public sealed record GcEditRow(Guid WriteId, string? BaseVersion, long Sequence, ReadOnlyMemory<byte> Payload);
