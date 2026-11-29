namespace Bazaar.Server.Gc.Read;

/// <summary>What woke a subscriber.</summary>
/// <param name="Resync">True after the listener reconnected: hints may have been missed, so compare every GC's head with its cursor.</param>
/// <param name="Heads">Newest seq hinted per GC since the subscriber last asked.</param>
public sealed record GcWake(bool Resync, IReadOnlyDictionary<Guid, long> Heads);
