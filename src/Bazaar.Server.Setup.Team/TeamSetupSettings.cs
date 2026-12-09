using Cdax.Settings;

namespace Bazaar.Server.Setup.Team;

/// <summary>The install-time roster key of the team step (doc 45 section 1.15a, PROPOSED).</summary>
public static class TeamSetupSettings
{
    /// <summary>Setting name of the roster template.</summary>
    public const string TemplateName = TeamSetupContract.TemplateName;

    /// <summary>The roster template to hire through the Talent Pool and the Council hiring gate. <c>none</c> hires nobody.</summary>
    public static readonly SettingKey<string> Template = new(
        "team.template", TeamRosterTemplates.None, SettingScope.Install, SettingRole.Operator,
        "The starting roster to hire through the Talent Pool and the Council hiring gate: none (default) or core-engineering. A hire waits for its Council vote.",
        validate: value => TeamRosterTemplates.Slugs.Contains(value, StringComparer.Ordinal) ? null : "must be one of: " + string.Join(", ", TeamRosterTemplates.Slugs) + ".");

    /// <summary>Every key of the step.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [Template];
}

/// <summary>This module's contribution to the settings registry (doc 03).</summary>
public sealed class TeamSetupSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => TeamSetupSettings.All;
}
