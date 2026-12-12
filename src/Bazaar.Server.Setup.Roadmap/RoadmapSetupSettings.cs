using Cdax.Settings;

namespace Bazaar.Server.Setup.Roadmap;

/// <summary>The install-time keys of the first-objective step (doc 45 section 1.15c, PROPOSED).</summary>
public static class RoadmapSetupSettings
{
    /// <summary>The title of the first objective; empty writes none.</summary>
    public static readonly SettingKey<string> FirstObjective = new(
        RoadmapSetupContract.TitleName, string.Empty, SettingScope.Install, SettingRole.Operator,
        "The title of the company's first roadmap objective. Setup writes it into the Vault as an active objective so the planning round and the intake have something to plan from. Empty (default) writes none.",
        validate: value => value.Length <= 120 ? null : "must be at most 120 characters.");

    /// <summary>One paragraph for the objective document body.</summary>
    public static readonly SettingKey<string> Summary = new(
        RoadmapSetupContract.SummaryName, string.Empty, SettingScope.Install, SettingRole.Operator,
        "One paragraph describing the first objective, written into its Vault document. Optional.",
        validate: value => value.Length <= 2000 ? null : "must be at most 2000 characters.");

    /// <summary>Every key of the step.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [FirstObjective, Summary];
}

/// <summary>This module's contribution to the settings registry (doc 03).</summary>
public sealed class RoadmapSetupSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => RoadmapSetupSettings.All;
}
