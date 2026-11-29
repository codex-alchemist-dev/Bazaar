using Bazaar.OfflineSync;

namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>One stored last-writer-wins value.</summary>
/// <param name="WriteId">The write that stored the value.</param>
/// <param name="Hlc">The write's hybrid logical clock stamp.</param>
/// <param name="Version">The version text a client names as its base version.</param>
/// <param name="Payload">The stored payload.</param>
public sealed record LwwEntry(Guid WriteId, Hlc Hlc, string Version, ReadOnlyMemory<byte> Payload);
