using System.Text.Json;
using System.Text.Json.Serialization;
using Cdax.Setup;

namespace Bazaar.Setup.Naming;

/// <summary>
/// Bazaar's first-run section (the owner's seed choices). Module.Setup no longer knows this section; Bazaar owns it and carries it
/// in the plan's <c>extensions.firstRun</c> key. Field names and shipped defaults are unchanged from the earlier typed section.
/// </summary>
public sealed class BazaarFirstRunSection
{
    /// <summary>Create the first group chat of type <c>general</c>.</summary>
    public bool SeedGeneralGc { get; init; } = true;

    /// <summary>The title of the first group chat.</summary>
    public string GeneralGcTitle { get; init; } = "General";

    /// <summary>Create the default agent on the seeded Claude Code CLI policy.</summary>
    public bool SeedDefaultAgent { get; init; } = true;

    /// <summary>The default agent's name. The owner decided it is "Claude" (2026-11-22).</summary>
    public string DefaultAgentName { get; init; } = "Claude";

    /// <summary>What the default agent is for, in the operator's words. May be empty.</summary>
    public string DefaultAgentPurpose { get; init; } = "";

    /// <summary>Selection profile for the default agent's route: balanced, latency, reliability, cost or quality.</summary>
    public string DefaultAgentProfile { get; init; } = "balanced";

    /// <summary>Model source ids the default agent may route through. Empty means every Claude source the gateway has.</summary>
    public List<string> DefaultAgentSources { get; init; } = [];

    /// <summary>The owner's own act: accept the current Constitution so the default agent may activate. Never true by default.</summary>
    public bool AcceptConstitution { get; init; }
}

/// <summary>The plan extension that carries <see cref="BazaarFirstRunSection"/> under <c>extensions.firstRun</c>.</summary>
public sealed class FirstRunPlanExtension : ISetupPlanExtension
{
    /// <summary>The extension key in a plan.</summary>
    public const string KeyName = "firstRun";

    /// <inheritdoc />
    public string Key => KeyName;

    /// <inheritdoc />
    public void Validate(JsonElement value, string path, List<SetupValidationIssue> issues)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            issues.Add(new SetupValidationIssue(SetupIssueSeverity.Error, path, "The first-run section must be an object."));
            return;
        }

        try
        {
            _ = JsonSerializer.Deserialize(value.GetRawText(), BazaarJsonContext.Default.BazaarFirstRunSection);
        }
        catch (JsonException)
        {
            issues.Add(new SetupValidationIssue(SetupIssueSeverity.Error, path, "The first-run section has a value of the wrong type."));
        }
    }
}

/// <summary>Reads Bazaar's own plan sections out of a setup plan.</summary>
public static class BazaarPlanSections
{
    /// <summary>The section as the JSON value a plan carries under <c>extensions.firstRun</c>.</summary>
    public static JsonElement ToExtensionValue(BazaarFirstRunSection section) =>
        JsonSerializer.SerializeToElement(section, BazaarJsonContext.Default.BazaarFirstRunSection);

    /// <summary>The first-run section of a plan, or the shipped defaults when the plan has none.</summary>
    public static BazaarFirstRunSection FirstRun(SetupPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Extensions.TryGetValue(FirstRunPlanExtension.KeyName, out var value)
            ? JsonSerializer.Deserialize(value.GetRawText(), BazaarJsonContext.Default.BazaarFirstRunSection) ?? new BazaarFirstRunSection()
            : new BazaarFirstRunSection();
    }
}

/// <summary>Source-generated JSON for Bazaar's plan sections: camel case and case-insensitive, as the earlier typed model read them.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(BazaarFirstRunSection))]
internal sealed partial class BazaarJsonContext : JsonSerializerContext;
