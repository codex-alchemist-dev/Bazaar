using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Rollout.Tests;

public class RolloutOptionsTests
{
    private static IConfigurationSection Section(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>("Bazaar:Rollout:" + v.Key, v.Value)))
            .Build()
            .GetSection(RolloutOptions.SectionName);

    [Fact]
    public void The_shipped_defaults_are_valid_and_conservative()
    {
        RolloutOptions options = RolloutOptions.Read(null);
        options.Validate();

        Assert.Equal((300, 2500, false), (options.Rings.CanaryBasisPoints, options.Rings.EarlyBasisPoints, options.RequireRecord));
        Assert.Equal(["canary", "early"], options.AutoRollbackRings.Order());
        Assert.Empty(options.DisabledGates);
    }

    [Fact]
    public void The_gate_cannot_be_disabled_for_the_broad_ring_of_stable()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => RolloutOptions.Read(Section(("DisabledGates", "stable:broad"))));
        Assert.Contains("broad ring of the stable channel", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Other_gates_can_be_disabled_but_a_malformed_gate_is_refused()
    {
        RolloutOptions options = RolloutOptions.Read(Section(("DisabledGates", "nightly:broad, beta:early")));

        Assert.False(options.IsGateEnabled(Bazaar.Server.Modules.Releases.ReleaseChannel.Nightly, Bazaar.Server.Modules.Releases.ReleaseRing.Broad));
        Assert.True(options.IsGateEnabled(Bazaar.Server.Modules.Releases.ReleaseChannel.Stable, Bazaar.Server.Modules.Releases.ReleaseRing.Broad));
        Assert.Throws<ArgumentException>(() => RolloutOptions.Read(Section(("DisabledGates", "stable-broad"))));
        Assert.Throws<ArgumentException>(() => RolloutOptions.Read(Section(("DisabledGates", "stable:everyone"))));
    }

    [Fact]
    public void A_threshold_may_tighten_but_never_loosen_below_the_floor()
    {
        RolloutOptions tighter = RolloutOptions.Read(Section(("Channels:Stable:CrashMultiple", "1.5"), ("Channels:Stable:ProbationHours", "48"), ("Channels:Nightly:ObservationMinutes", "20")));
        Assert.Equal(1.5m, tighter.Profiles[Cdax.Kodo.Rings.ReleaseChannel.Stable].Halt.CrashMultiple);
        Assert.Equal(TimeSpan.FromHours(48), tighter.Profiles[Cdax.Kodo.Rings.ReleaseChannel.Stable].Probation);

        Assert.Throws<ArgumentOutOfRangeException>(() => RolloutOptions.Read(Section(("Channels:Stable:CrashMultiple", "3"))));
        Assert.Throws<ArgumentOutOfRangeException>(() => RolloutOptions.Read(Section(("Channels:Ltsc:MinSessions", "10"))));
        Assert.Throws<ArgumentOutOfRangeException>(() => RolloutOptions.Read(Section(("Channels:Beta:ObservationMinutes", "240"))));
    }

    [Fact]
    public void Ring_sizes_and_the_interval_are_range_checked()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RolloutOptions.Read(Section(("CanaryBasisPoints", "4000"))));
        Assert.Throws<ArgumentOutOfRangeException>(() => RolloutOptions.Read(Section(("CanaryBasisPoints", "500"), ("EarlyBasisPoints", "400"))));
        Assert.Throws<ArgumentOutOfRangeException>(() => RolloutOptions.Read(Section(("EvaluationIntervalSeconds", "5"))));
        Assert.Throws<FormatException>(() => RolloutOptions.Read(Section(("CanaryBasisPoints", "many"))));
        Assert.Equal((200, 1000), (RolloutOptions.Read(Section(("CanaryBasisPoints", "200"), ("EarlyBasisPoints", "1000"))).Rings.CanaryBasisPoints, 1000));
    }

    [Fact]
    public void Auto_rollback_can_be_narrowed_but_never_turned_on_for_the_broad_ring()
    {
        RolloutOptions narrowed = RolloutOptions.Read(Section(("AutoRollbackRings", "canary")));
        Assert.True(narrowed.AutoRollsBack(Bazaar.Server.Modules.Releases.ReleaseRing.Canary));
        Assert.False(narrowed.AutoRollsBack(Bazaar.Server.Modules.Releases.ReleaseRing.Early));
        Assert.Empty(RolloutOptions.Read(Section(("AutoRollbackRings", ""))).AutoRollbackRings);
        Assert.Throws<ArgumentException>(() => RolloutOptions.Read(Section(("AutoRollbackRings", "canary,broad"))));
    }

    [Fact]
    public void Lists_are_read_as_comma_separated_install_ids()
    {
        RolloutOptions options = RolloutOptions.Read(Section(("CanaryInstalls", "owner-pc, cdax"), ("EarlyInstalls", "friend-1"), ("RequireRecord", "true")));

        Assert.Equal(["cdax", "owner-pc"], options.CanaryInstalls.Order());
        Assert.Equal(["friend-1"], options.EarlyInstalls);
        Assert.True(options.RequireRecord);
    }
}
