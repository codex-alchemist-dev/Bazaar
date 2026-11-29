namespace Bazaar.Server.MemberRoster.Postgres;

/// <summary>
/// The provider this project declares for the MemberRoster module (module manifest rule, section F). It supplies the Postgres store behind
/// the neutral MemberRoster port and is composed by the host with <c>AddBazaarMemberRosterPostgres</c>.
/// </summary>
public static class MemberRosterPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "member-roster-postgres";
}
