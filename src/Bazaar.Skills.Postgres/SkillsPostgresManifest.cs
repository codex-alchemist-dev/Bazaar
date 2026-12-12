namespace Bazaar.Skills.Postgres;

/// <summary>The provider this project declares for the Skills module (module manifest rule, section F): the Postgres store behind <see cref="ISkillStore"/>.</summary>
public static class SkillsPostgresManifest
{
    /// <summary>Stable id of this provider.</summary>
    public const string ProviderId = "skills-postgres";
}
