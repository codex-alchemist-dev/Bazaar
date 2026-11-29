namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>The answer of the transition rules for a status change.</summary>
/// <param name="Allowed">Whether the transition may apply.</param>
/// <param name="Reason">Why it is not allowed, when <paramref name="Allowed"/> is false.</param>
public sealed record TransitionDecision(bool Allowed, string? Reason = null);
