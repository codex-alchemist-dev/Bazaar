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

    private static readonly string[] _knownKeys =
    [
        "seedGeneralGc", "generalGcTitle", "seedDefaultAgent", "defaultAgentName", "defaultAgentPurpose", "defaultAgentProfile",
        "defaultAgentSources", "acceptConstitution"
    ];

    private const int _maxNameLength = 100;

    /// <inheritdoc />
    public void Validate(JsonElement value, string path, List<SetupValidationIssue> issues)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            issues.Add(Error(path, "The first-run section must be an object."));
            return;
        }

        var unknown = false;
        foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (!_knownKeys.Contains(property.Name, StringComparer.Ordinal))
            {
                issues.Add(Error(path + "." + property.Name, "is not a known key for this file (unknown keys are rejected)."));
                unknown = true;
            }
        }

        BazaarFirstRunSection? section;
        try
        {
            section = JsonSerializer.Deserialize(value.GetRawText(), BazaarJsonContext.Default.BazaarFirstRunSection);
        }
        catch (JsonException)
        {
            issues.Add(Error(path, "The first-run section has a value of the wrong type."));
            return;
        }

        if (section is null || unknown)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(section.GeneralGcTitle) || section.GeneralGcTitle.Length > _maxNameLength)
        {
            issues.Add(Error(path + ".generalGcTitle", $"must be 1 to {_maxNameLength} characters."));
        }

        if (string.IsNullOrWhiteSpace(section.DefaultAgentName) || section.DefaultAgentName.Length > _maxNameLength)
        {
            issues.Add(Error(path + ".defaultAgentName", $"must be 1 to {_maxNameLength} characters."));
        }

        if (section.DefaultAgentPurpose is null || section.DefaultAgentPurpose.Length > 500)
        {
            issues.Add(Error(path + ".defaultAgentPurpose", "must be at most 500 characters."));
        }

        if (section.DefaultAgentProfile is null || !BazaarTemplateRules.IsSlug(section.DefaultAgentProfile))
        {
            issues.Add(Error(path + ".defaultAgentProfile", "must be a lower-case profile name, for example balanced."));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < section.DefaultAgentSources.Count; i++)
        {
            var id = section.DefaultAgentSources[i];
            var itemPath = $"{path}.defaultAgentSources[{i}]";
            if (id is null || !BazaarTemplateRules.IsSlug(id))
            {
                issues.Add(Error(itemPath, "must be a lower-case model source id."));
            }
            else if (!seen.Add(id))
            {
                issues.Add(Error(itemPath, "is listed twice."));
            }
        }
    }

    private static SetupValidationIssue Error(string path, string message) => new(SetupIssueSeverity.Error, path, message);
}

/// <summary>The plan extension <c>extensions.gcPartitionCount</c>: the hash partition count of the GC log (doc 04), 1 to 1024, default 16.</summary>
public sealed class GcPartitionCountPlanExtension : ISetupPlanExtension
{
    /// <summary>The extension key in a plan.</summary>
    public const string KeyName = "gcPartitionCount";

    /// <summary>The shipped default partition count.</summary>
    public const int Default = 16;

    /// <inheritdoc />
    public string Key => KeyName;

    /// <inheritdoc />
    public JsonElement? DefaultValue { get; } = JsonSerializer.SerializeToElement(Default, BazaarJsonContext.Default.Int32);

    /// <inheritdoc />
    public void Validate(JsonElement value, string path, List<SetupValidationIssue> issues)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var count) || count is < 1 or > 1024)
        {
            issues.Add(new SetupValidationIssue(SetupIssueSeverity.Error, path, "must be 1 to 1024 (doc 04 default 16)."));
        }
    }
}

/// <summary>Reads Bazaar's own plan sections out of a setup plan.</summary>
public static class BazaarPlanSections
{
    /// <summary>The section as the JSON value a plan carries under <c>extensions.firstRun</c>.</summary>
    public static JsonElement ToExtensionValue(BazaarFirstRunSection section) =>
        JsonSerializer.SerializeToElement(section, BazaarJsonContext.Default.BazaarFirstRunSection);

    /// <summary>The GC log's hash partition count of a plan, or the shipped default (16) when the plan has none.</summary>
    public static int GcPartitionCount(SetupPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Extensions.TryGetValue(GcPartitionCountPlanExtension.KeyName, out var value) && value.TryGetInt32(out var count)
            ? count
            : GcPartitionCountPlanExtension.Default;
    }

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
[JsonSerializable(typeof(int))]
internal sealed partial class BazaarJsonContext : JsonSerializerContext;
