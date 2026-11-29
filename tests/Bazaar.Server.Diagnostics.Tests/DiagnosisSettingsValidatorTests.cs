using Bazaar.Server.Diagnostics.Abstractions;
using Cdax.Telemetry.Consent;

namespace Bazaar.Server.Diagnostics.Tests;

public sealed class DiagnosisSettingsValidatorTests
{
    private const string _model = "diag-small";

    private static DiagnosisValidationContext Context(bool coworker = true) =>
        new(coworker, [_model]);

    private static DiagnosisSettings Resolved() => DiagnosisSettings.Default with { Model = _model };

    [Fact]
    public void A_resolved_default_is_valid_with_nothing_to_approve()
    {
        var result = DiagnosisSettingsValidator.Validate(Resolved(), current: null, Context());

        Assert.True(result.IsValid);
        Assert.Empty(result.RequiresOwnerApproval);
    }

    [Fact]
    public void Diagnosis_on_without_a_resolved_model_is_refused()
    {
        var result = DiagnosisSettingsValidator.Validate(DiagnosisSettings.Default, current: null, Context());

        Assert.False(result.IsValid);
        Assert.Contains(result.Problems, problem => problem.Contains(DiagnosisSettingKeys.Model, StringComparison.Ordinal));
    }

    [Fact]
    public void A_model_off_the_whitelist_is_refused()
    {
        var result = DiagnosisSettingsValidator.Validate(Resolved() with { Model = "not-whitelisted" }, current: null, Context());

        Assert.False(result.IsValid);
    }

    [Fact]
    public void Npu_diagnosis_without_the_coworker_module_is_refused()
    {
        var result = DiagnosisSettingsValidator.Validate(Resolved() with { Npu = true }, Resolved(), Context(coworker: false));

        Assert.False(result.IsValid);
        Assert.Contains(result.Problems, problem => problem.Contains(DiagnosisSettingKeys.Npu, StringComparison.Ordinal));
    }

    [Fact]
    public void Npu_diagnosis_with_the_coworker_module_needs_owner_approval()
    {
        var result = DiagnosisSettingsValidator.Validate(Resolved() with { Npu = true }, Resolved(), Context());

        Assert.True(result.IsValid);
        Assert.Equal([DiagnosisSettingKeys.Npu], result.RequiresOwnerApproval);
    }

    [Fact]
    public void Automatic_diagnosis_and_posting_to_issues_need_approval_when_entered()
    {
        var result = DiagnosisSettingsValidator.Validate(
            Resolved() with { Mode = ConsentMode.Auto, IssuePost = DiagnosisPostMode.On },
            Resolved(),
            Context());

        Assert.Contains(DiagnosisSettingKeys.Mode, result.RequiresOwnerApproval);
        Assert.Contains(DiagnosisSettingKeys.IssuePost, result.RequiresOwnerApproval);
    }

    [Fact]
    public void Diagnosis_keys_are_bazaar_prefixed_and_distinct()
    {
        Assert.All(DiagnosisSettingKeys.All, key => Assert.StartsWith("bazaar.diagnosis.", key, StringComparison.Ordinal));
        Assert.Equal(DiagnosisSettingKeys.All.Count, DiagnosisSettingKeys.All.Distinct(StringComparer.Ordinal).Count());
    }
}
