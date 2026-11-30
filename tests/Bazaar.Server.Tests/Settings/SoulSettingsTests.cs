using Cdax.Core;
using System.Text.Json;
using Bazaar.Server.Settings;
using Cdax.Core;
using Cdax.Settings;

namespace Bazaar.Server.Tests.Settings;

/// <summary>The doc 07 <c>soul.*</c> rows: registration, defaults and value checks. Pure: no database.</summary>
public sealed class SoulSettingsTests
{
    private static readonly SettingActor _operator = new(Principal.User("operator-dom"), SettingRole.Operator);

    private static SettingEvaluation Eval(SettingDefinition definition, string json)
    {
        using var doc = JsonDocument.Parse(json);
        return definition.Evaluate(_operator, doc.RootElement);
    }

    [Fact]
    public void Registry_holds_every_doc_07_soul_key_with_its_default()
    {
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["soul.promotion.peer_review_weight"] = "0",
            ["soul.lesson_transfer_approver"] = "\"architect\"",
            ["soul.charter_change_approver"] = "\"owner\"",
            ["soul.retired_history"] = "\"readonly-until-erasure\"",
            ["soul.export_licence"] = "\"none\"",
            ["soul.whitelist_change_bigger"] = "true",
        };

        var registered = BuiltInSettingRegistries.Known.Definitions
            .Where(d => d.Name.StartsWith("soul.", StringComparison.Ordinal))
            .ToDictionary(d => d.Name, d => d.DefaultValueJson, StringComparer.Ordinal);

        Assert.Equal(expected.Keys.OrderBy(k => k, StringComparer.Ordinal), registered.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (name, json) in expected)
        {
            Assert.Equal(json, registered[name]);
            var definition = BuiltInSettingRegistries.Known.Definitions.Single(d => d.Name == name);
            Assert.Equal(SettingScope.Install, definition.Scope);
            Assert.Equal(SettingRole.Operator, definition.WhoMayChange);
        }
    }

    [Fact]
    public void Every_soul_default_passes_its_own_check()
    {
        foreach (var definition in SoulSettings.All)
        {
            using var doc = JsonDocument.Parse(definition.DefaultValueJson);
            Assert.Null(definition.CheckValue(doc.RootElement));
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.5")]
    [InlineData("1")]
    public void Peer_review_weight_accepts_the_closed_range(string json)
    {
        Assert.Equal(SettingWriteOutcome.Accepted, Eval(SoulSettings.PromotionPeerReviewWeight, json).Outcome);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("-0.1")]
    public void Peer_review_weight_rejects_values_outside_the_range(string json)
    {
        var result = Eval(SoulSettings.PromotionPeerReviewWeight, json);
        Assert.Equal(SettingWriteOutcome.Rejected, result.Outcome);
        Assert.Contains("from 0 to 1", result.Reason);
    }

    [Fact]
    public void Enum_rows_reject_unknown_values()
    {
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(SoulSettings.LessonTransferApprover, "\"bogus\"").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(SoulSettings.CharterChangeApprover, "\"council\"").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(SoulSettings.RetiredHistory, "\"readonly_indefinite\"").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(SoulSettings.LessonTransferApprover, "0").Outcome);
    }

    [Fact]
    public void Retired_history_keeps_the_hyphenated_wire_names()
    {
        Assert.Equal(SettingWriteOutcome.Accepted, Eval(SoulSettings.RetiredHistory, "\"readonly-indefinite\"").Outcome);
    }

    [Theory]
    [InlineData("\"AGPL-3.0-only\"")]
    [InlineData("\"none\"")]
    public void Export_licence_accepts_none_or_an_spdx_style_id(string json)
    {
        Assert.Equal(SettingWriteOutcome.Accepted, Eval(SoulSettings.ExportLicence, json).Outcome);
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"MIT OR Apache\"")]
    public void Export_licence_rejects_text_that_is_not_an_spdx_id(string json)
    {
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(SoulSettings.ExportLicence, json).Outcome);
    }
}
