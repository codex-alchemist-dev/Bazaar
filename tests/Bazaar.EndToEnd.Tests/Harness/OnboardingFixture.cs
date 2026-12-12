using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// One Bazaar whose "onboarding" agent is seeded in the Onboarding state with no inbox item, as a hire is right after the state move and a
/// crash before the enqueue. The onboarding pass then repairs it (docs/design/06, "Onboarding of hired agents"), and the pass runs fast.
/// </summary>
public sealed class OnboardingFixture : EndToEndFixture
{
    /// <inheritdoc />
    protected override IEnumerable<string> ExtraKeys() => ["--Bazaar:Onboarding:PassInterval=00:00:01"];

    /// <inheritdoc />
    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("UPDATE agent SET state = 'onboarding' WHERE agent_id = $1");
        cmd.Parameters.AddWithValue(LaneOf("onboarding").AgentId);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
