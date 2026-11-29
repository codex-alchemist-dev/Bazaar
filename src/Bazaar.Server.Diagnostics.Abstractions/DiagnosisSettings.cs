using Cdax.Telemetry.Consent;

namespace Bazaar.Server.Diagnostics.Abstractions;

/// <summary>
/// The keys of the Bazaar diagnosis feature (doc 43 section 7.3). The generic crash-report keys live in
/// <c>cdax.telemetry.*</c>; these four belong to the product, which runs diagnosis on the server or an NPU.
/// </summary>
public static class DiagnosisSettingKeys
{
    /// <summary>Server-side diagnosis mode.</summary>
    public const string Mode = "bazaar.diagnosis.mode";

    /// <summary>The diagnosis model, from the diagnosis-role whitelist.</summary>
    public const string Model = "bazaar.diagnosis.model";

    /// <summary>Whether diagnoses are posted to the filed issue.</summary>
    public const string IssuePost = "bazaar.diagnosis.issue_post";

    /// <summary>On-device NPU diagnosis.</summary>
    public const string Npu = "bazaar.diagnosis.npu";

    /// <summary>Every key of the diagnosis feature, in declaration order.</summary>
    public static IReadOnlyList<string> All { get; } = [Mode, Model, IssuePost, Npu];
}

/// <summary>Whether a diagnosis is posted to the GitHub issue.</summary>
public enum DiagnosisPostMode
{
    /// <summary>Diagnoses stay on the server.</summary>
    Off,

    /// <summary>Diagnoses are posted to the issue, labelled "unverified diagnosis".</summary>
    On,
}

/// <summary>The diagnosis settings for one installation, with the shipped defaults.</summary>
public sealed record DiagnosisSettings
{
    /// <summary>Server-side diagnosis mode. Default <see cref="ConsentMode.Ask"/>.</summary>
    public ConsentMode Mode { get; init; } = ConsentMode.Ask;

    /// <summary>The diagnosis model. Null means setup has not resolved it; refused while diagnosis is on.</summary>
    public string? Model { get; init; }

    /// <summary>Whether diagnoses are posted to the issue. Default <see cref="DiagnosisPostMode.Off"/>.</summary>
    public DiagnosisPostMode IssuePost { get; init; } = DiagnosisPostMode.Off;

    /// <summary>On-device NPU diagnosis. Default false.</summary>
    public bool Npu { get; init; }

    /// <summary>The shipped defaults. The model is resolved by setup.</summary>
    public static DiagnosisSettings Default { get; } = new();
}

/// <summary>Facts the diagnosis validator needs but does not own.</summary>
/// <param name="CoworkerModuleEnabled">Whether the local coworker module is enabled on this head.</param>
/// <param name="WhitelistedModels">Model ids whitelisted for the diagnosis role. Compared ordinally.</param>
public sealed record DiagnosisValidationContext(bool CoworkerModuleEnabled, IReadOnlyCollection<string> WhitelistedModels);

/// <summary>
/// Validates the diagnosis settings at save, with the same shape as the generic crash-report validator. Pure: it
/// reports every problem and never throws for bad values.
/// </summary>
public static class DiagnosisSettingsValidator
{
    /// <summary>Validates <paramref name="proposed"/> against <paramref name="current"/> (null means the defaults).</summary>
    public static ConsentValidationResult Validate(DiagnosisSettings proposed, DiagnosisSettings? current, DiagnosisValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(proposed);
        ArgumentNullException.ThrowIfNull(context);

        var baseline = current ?? DiagnosisSettings.Default;
        var problems = new List<string>();

        if (!Enum.IsDefined(proposed.Mode))
        {
            problems.Add($"{DiagnosisSettingKeys.Mode} has an unknown value '{proposed.Mode}'.");
        }

        if (!Enum.IsDefined(proposed.IssuePost))
        {
            problems.Add($"{DiagnosisSettingKeys.IssuePost} has an unknown value '{proposed.IssuePost}'.");
        }

        if (proposed.Model is null)
        {
            if (proposed.Mode != ConsentMode.Off)
            {
                problems.Add($"{DiagnosisSettingKeys.Model} must be resolved at setup while {DiagnosisSettingKeys.Mode} is {proposed.Mode.ToString().ToLowerInvariant()}.");
            }
        }
        else if (!context.WhitelistedModels.Contains(proposed.Model, StringComparer.Ordinal))
        {
            problems.Add($"{DiagnosisSettingKeys.Model} '{proposed.Model}' is not on the diagnosis-role whitelist.");
        }

        if (proposed.Npu && !context.CoworkerModuleEnabled)
        {
            problems.Add($"{DiagnosisSettingKeys.Npu} needs the local coworker module, which is disabled on this head.");
        }

        var approvals = new List<string>();
        if (proposed.Mode == ConsentMode.Auto && baseline.Mode != ConsentMode.Auto)
        {
            approvals.Add(DiagnosisSettingKeys.Mode);
        }

        if (proposed.IssuePost == DiagnosisPostMode.On && baseline.IssuePost != DiagnosisPostMode.On)
        {
            approvals.Add(DiagnosisSettingKeys.IssuePost);
        }

        if (proposed.Npu && !baseline.Npu)
        {
            approvals.Add(DiagnosisSettingKeys.Npu);
        }

        return new ConsentValidationResult(problems, approvals);
    }
}
