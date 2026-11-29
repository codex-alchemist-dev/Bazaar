namespace Bazaar.Server.Fun.Ward;

/// <summary>The outcome of an admission or discharge request.</summary>
/// <param name="Accepted">True when the transition happened.</param>
/// <param name="Stay">The stay after the request; unchanged when refused.</param>
/// <param name="Refusal">Why the request was refused, or null when accepted.</param>
public sealed record WardDecision(bool Accepted, WardStay? Stay, string? Refusal)
{
    /// <summary>A refused request with a reason.</summary>
    public static WardDecision Refuse(string reason, WardStay? stay) => new(false, stay, reason);

    /// <summary>An accepted request.</summary>
    public static WardDecision Accept(WardStay stay) => new(true, stay, null);
}
