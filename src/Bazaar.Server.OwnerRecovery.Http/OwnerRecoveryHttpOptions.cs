namespace Bazaar.Server.OwnerRecovery.Http;

/// <summary>
/// Operator settings of the recovery routes (section <c>Bazaar:Backup:OwnerRecovery:Http</c>). There is no default relying party or
/// origin: with either missing the quorum routes answer 503. The rate limits tighten, never switch off (a value below 1 is raised to 1).
/// </summary>
public sealed class OwnerRecoveryHttpOptions
{
    /// <summary>The configuration section path.</summary>
    public const string SectionName = "Bazaar:Backup:OwnerRecovery:Http";

    /// <summary>The WebAuthn relying-party id. Falls back to the shared <c>signin:rpId</c> key.</summary>
    public string? RelyingPartyId { get; set; }

    /// <summary>The exact https origins the hardware keys sign for.</summary>
    public string[] AllowedOrigins { get; set; } = [];

    /// <summary>Unauthenticated requests per minute from one address.</summary>
    public int MaxRequestsPerMinutePerIp { get; set; } = 30;

    /// <summary>Unauthenticated requests per minute naming one member.</summary>
    public int MaxRequestsPerMinutePerMember { get; set; } = 10;

    /// <summary>How long a challenge issued before any case exists stays valid.</summary>
    public int PendingChallengeMinutes { get; set; } = 5;
}
