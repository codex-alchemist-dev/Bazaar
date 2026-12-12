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

    /// <summary>Setting name of the intake switch.</summary>
    public const string IntakeName = TeamSetupContract.IntakeName;

    /// <summary>Wires agent task creation (doc 12 intake): the company project, the Vault, and the planning role tool.</summary>
    public static readonly SettingKey<bool> Intake = new(
        "team.intake", false, SettingScope.Install, SettingRole.Operator,
        "Wires agent task creation for the starting roster: makes the company project, points intake at the Constitution Vault, and queues kanban.create_task for the Architect role. Off by default. The tool still needs your device-signed approval; applying the plan does not give it.");

    /// <summary>Setting name of the work-loop switch.</summary>
    public const string WorkLoopName = TeamSetupContract.WorkLoopName;

    /// <summary>Asks the work-loop tool bundle for the roster and writes the Ryusei project id (doc 45 1.15a).</summary>
    public static readonly SettingKey<bool> WorkLoop = new(
        "team.work_loop", false, SettingScope.Install, SettingRole.Operator,
        "Lets the starting roster keep its own work moving: board, scheduling and coding tools as one named bundle (work-loop), and the company project as the Ryusei schedule project. Off by default. The tools need one device-signed approval of the bundle; applying the plan does not give it.");

    /// <summary>Every key of the step.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [Template, Intake, WorkLoop];
}

/// <summary>This module's contribution to the settings registry (doc 03).</summary>
public sealed class TeamSetupSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => TeamSetupSettings.All;
}
