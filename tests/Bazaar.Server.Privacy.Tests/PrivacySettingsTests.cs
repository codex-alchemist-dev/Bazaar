using Cdax.Core;
using System.Text.Json;
using Bazaar.Server.Settings;
using Cdax.Settings;

namespace Bazaar.Server.Privacy.Tests;

/// <summary>privacy.profile and privacy.overlays (doc 32, Settings table) and the overlay presets (doc 32 section 9).</summary>
public sealed class PrivacySettingsTests
{
    private static readonly SettingActor _owner = new(Principal.User("owner"), SettingRole.Owner);

    private static readonly SettingRegistry _known = BuiltInSettingRegistries.WithContributions([new PrivacySettingContribution()]);

    private static SettingEvaluation Eval(string name, string json)
    {
        Assert.True(_known.TryGet(name, out var definition));
        Assert.NotNull(definition);
        using var doc = JsonDocument.Parse(json);
        return definition.Evaluate(_owner, doc.RootElement);
    }

    [Fact]
    public void The_contribution_registers_the_two_keys_at_install_scope_for_the_owner()
    {
        var names = new PrivacySettingContribution().Settings.Select(d => d.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["privacy.overlays", "privacy.profile"], names);
        foreach (var definition in PrivacySettings.All)
        {
            Assert.True(_known.Contains(definition), definition.Name);
            Assert.Equal(SettingScope.Install, definition.Scope);
            Assert.Equal(SettingRole.Owner, definition.WhoMayChange);
        }
    }

    [Fact]
    public void Defaults_are_the_doc_32_table_values()
    {
        Assert.Equal("personal", PrivacySettings.Profile.Default);
        Assert.Equal(["eu-uk", "california", "philippines"], PrivacySettings.Overlays.Default);
    }

    [Theory]
    [InlineData("\"personal\"")]
    [InlineData("\"company-global\"")]
    public void A_known_profile_is_held_for_owner_approval(string json)
    {
        var evaluation = Eval("privacy.profile", json);

        Assert.Equal(SettingWriteOutcome.PendingApproval, evaluation.Outcome);
        Assert.Equal(ApprovalTier.Tier2, evaluation.ApprovalTier);
    }

    [Theory]
    [InlineData("\"Personal\"")]
    [InlineData("\"company\"")]
    [InlineData("\"\"")]
    [InlineData("7")]
    public void An_unknown_profile_is_rejected(string json) =>
        Assert.Equal(SettingWriteOutcome.Rejected, Eval("privacy.profile", json).Outcome);

    [Theory]
    [InlineData("[\"eu-uk\"]")]
    [InlineData("[]")]
    [InlineData("[\"philippines\",\"california\",\"eu-uk\"]")]
    public void A_subset_of_overlays_is_held_for_owner_approval(string json) =>
        Assert.Equal(SettingWriteOutcome.PendingApproval, Eval("privacy.overlays", json).Outcome);

    [Theory]
    [InlineData("[\"us\"]")]
    [InlineData("[\"eu-uk\",\"eu-uk\"]")]
    [InlineData("\"eu-uk\"")]
    public void An_unknown_or_repeated_overlay_is_rejected(string json) =>
        Assert.Equal(SettingWriteOutcome.Rejected, Eval("privacy.overlays", json).Outcome);

    [Fact]
    public void Every_overlay_has_a_preset_that_flags_counsel_text_open()
    {
        Assert.Equal(PrivacySettingNames.AllOverlays.Order(StringComparer.Ordinal), PrivacyPresets.Overlays.Select(o => o.Id).Order(StringComparer.Ordinal));
        foreach (var overlay in PrivacyPresets.Overlays)
        {
            Assert.True(overlay.CounselTextOpen, overlay.Id);
            Assert.NotEmpty(overlay.CounselTopics);
            Assert.Same(overlay, PrivacyPresets.FindOverlay(overlay.Id));
        }

        Assert.Null(PrivacyPresets.FindOverlay("us"));
    }

    [Fact]
    public void Every_profile_has_a_preset()
    {
        Assert.Equal(PrivacySettingNames.Profiles, PrivacyPresets.Profiles.Select(p => p.Id));
        Assert.All(PrivacyPresets.Profiles, p => Assert.NotNull(PrivacyPresets.FindProfile(p.Id)));
    }
}
