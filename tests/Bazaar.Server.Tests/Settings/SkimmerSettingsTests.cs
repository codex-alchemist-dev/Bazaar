using Cdax.Core;
using System.Text.Json;
using Bazaar.Server.Settings;
using Bazaar.Server.Skimmer.Digest;
using Bazaar.Server.Skimmer.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Settings;

/// <summary>The <c>skimmer.*</c> keys from doc 13: defaults, approval and registration (database-free).</summary>
public sealed class SkimmerSettingsTests
{
    private static readonly SettingActor _operator = new(Principal.User("operator"), SettingRole.Operator);

    /// <summary>Outcome of a write of <paramref name="value"/> by an operator, in wire form.</summary>
    private static SettingWriteOutcome Outcome<T>(SettingKey<T> key, T value) =>
        key.Evaluate(_operator, JsonSerializer.SerializeToElement(value, SettingJson.Options)).Outcome;

    [Fact]
    public void Scoring_defaults_match_doc_13()
    {
        Assert.Equal(7000, SkimmerSettings.ThresholdBpKey.Default);
        Assert.Equal(5000, SkimmerSettings.ScorerTimeoutMsKey.Default);
        Assert.Equal("claude-haiku-5-5", SkimmerSettings.ScorerModelKey.Default);
        Assert.Equal(200, SkimmerSettings.QueueDepthLimitKey.Default);
        Assert.Equal(SkimmerOutagePolicy.RulesOnly, SkimmerSettings.OutagePolicyKey.Default);
        Assert.Equal(DigestQuoteMode.Reference, SkimmerSettings.DigestQuoteModeKey.Default);
    }

    [Fact]
    public void Wake_all_during_an_outage_needs_owner_approval_but_rules_only_does_not()
    {
        Assert.Equal(SettingWriteOutcome.PendingApproval, Outcome(SkimmerSettings.OutagePolicyKey, SkimmerOutagePolicy.WakeAll));
        Assert.Equal(SettingWriteOutcome.Accepted, Outcome(SkimmerSettings.OutagePolicyKey, SkimmerOutagePolicy.RulesOnly));
    }

    [Fact]
    public void Gate_settings_always_need_owner_approval()
    {
        Assert.Equal(SettingWriteOutcome.PendingApproval, Outcome(SkimmerSettings.ThresholdBpKey, 8000));
        Assert.Equal(SettingWriteOutcome.PendingApproval, Outcome(SkimmerSettings.DmAlwaysWakesKey, false));
    }

    [Fact]
    public void A_threshold_outside_basis_points_is_refused()
    {
        Assert.Equal(SettingWriteOutcome.Rejected, Outcome(SkimmerSettings.ThresholdBpKey, 10001));
    }

    [Fact]
    public void Encrypted_excerpts_are_refused_until_doc_14_lands()
    {
        Assert.Equal(SettingWriteOutcome.Rejected, Outcome(SkimmerSettings.DigestQuoteModeKey, DigestQuoteMode.EncryptedExcerpt));
    }

    [Fact]
    public void The_contribution_is_registered_with_the_built_in_keys()
    {
        var registry = BuiltInSettingRegistries.WithContributions([new SkimmerSettingContribution()]);

        foreach (var key in SkimmerSettings.All)
        {
            Assert.True(registry.Contains(key), key.Name);
        }
    }
}
