using Bazaar.Server.Host.Startup;

namespace Bazaar.Server.Host.Tests.Startup;

public sealed class LegacySettingKeysTests
{
    [Fact]
    public void A_value_stored_under_the_old_generic_key_still_applies()
    {
        var store = new Dictionary<string, string>(StringComparer.Ordinal) { ["telemetry.crash.retention_days"] = "45" };

        Assert.Equal("45", LegacySettingKeys.Read(store, "cdax.telemetry.retention_days"));
    }

    [Fact]
    public void A_value_stored_under_the_old_diagnosis_key_still_applies()
    {
        var store = new Dictionary<string, string>(StringComparer.Ordinal) { ["telemetry.crash.diagnosis_model"] = "diag-small" };

        Assert.Equal("diag-small", LegacySettingKeys.Read(store, "bazaar.diagnosis.model"));
    }

    [Fact]
    public void A_new_key_that_is_stored_wins_over_the_old_one()
    {
        var store = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["telemetry.crash.retention_days"] = "45",
            ["cdax.telemetry.retention_days"] = "60",
        };

        Assert.Equal("60", LegacySettingKeys.Read(store, "cdax.telemetry.retention_days"));
    }

    [Fact]
    public void A_key_stored_nowhere_reads_as_null()
    {
        var store = new Dictionary<string, string>(StringComparer.Ordinal);

        Assert.Null(LegacySettingKeys.Read(store, "cdax.telemetry.mode"));
    }

    [Fact]
    public void Every_old_key_maps_to_a_distinct_new_key()
    {
        Assert.All(LegacySettingKeys.Map.Keys, legacy => Assert.StartsWith("telemetry.crash.", legacy, StringComparison.Ordinal));
        Assert.Equal(LegacySettingKeys.Map.Count, LegacySettingKeys.Map.Values.Distinct(StringComparer.Ordinal).Count());
    }
}
