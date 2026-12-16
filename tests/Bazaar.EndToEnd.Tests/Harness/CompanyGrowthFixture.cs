using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// A host whose company starts empty: no seeded group chat and no seeded agent (GAPS.md gap 2, the run-time half). Only the owner row and
/// the round-the-clock shift are written, as a setup apply would write the owner; the agent and the chats are then made through the
/// host's own HTTP routes (doc 45 section 1.15b). The onboarding pass runs fast.
/// </summary>
public sealed class CompanyGrowthFixture : EndToEndFixture
{
    protected override bool SeedsLanes => false;

    private static readonly Guid _vaultId = new("0e2e0000-0000-4000-8000-0000000003d1");

    private string VaultRepo => Path.Combine(DataRoot, "vault-mount", "vault");

    protected override IEnumerable<string> ExtraKeys() =>
    [
        "--Bazaar:Onboarding:PassInterval=00:00:01",
        // A hire writes the new agent's Soul into the Vault. The Vault is always sealed (doc 61): the server makes it inside the mount root on start.
        $"--Memory:Vault:RepoPath={VaultRepo}",
        "--Bazaar:SealedVault:MountRootAttested=true",
        $"--Bazaar:SealedGit:TempRoot={Path.Combine(DataRoot, "vault-mount", "tmp")}",
        $"--Memory:Vault:VaultId={_vaultId}",
        "--Memory:Vault:WriterName=Bazaar",
        "--Memory:Vault:WriterEmail=bazaar@bazaar.invalid",
        "--Memory:Vault:AuthorEmailFormat={agent}@bazaar.invalid",
        $"--Constellation:VaultId={_vaultId}",
    ];

    protected override async Task SeedExtraAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var owner = db.CreateCommand("INSERT INTO human (id, display_name, role, status) VALUES ($1, 'E2E Owner', 'owner', 'active') ON CONFLICT DO NOTHING");
        owner.Parameters.AddWithValue(OwnerId);
        await owner.ExecuteNonQueryAsync(ct);

        // SeedsLanes is off, so the harness wrote no shift: the shipped one is office hours, which would rest the hired agent whenever the suite runs at night.
        foreach (var (key, json) in new[]
        {
            ("schedule.default_shift", "{\"days\":\"Mon-Sun\",\"start\":\"00:00\",\"end\":\"23:59\",\"tz\":\"UTC\"}"),
            ("schedule.default_curfew", "{}"),
        })
        {
            await using var setting = db.CreateCommand("INSERT INTO setting (key, scope, scope_id, value, updated_by) VALUES ($1, 'install', '', $2::jsonb, 'e2e-harness') ON CONFLICT DO NOTHING");
            setting.Parameters.AddWithValue(key);
            setting.Parameters.AddWithValue(System.Text.Json.JsonSerializer.Serialize(json));
            await setting.ExecuteNonQueryAsync(ct);
        }
    }
}
