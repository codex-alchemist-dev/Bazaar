using Bazaar.Server.Git;
using Bazaar.Server.Setup.Roadmap;
using Bazaar.Server.Vault.Git;
using Bazaar.Server.Vault.Index;
using Bazaar.Server.Vault.Links;
using Bazaar.Server.Vault.Postgres;
using Cdax.Setup;
using Npgsql;

namespace Bazaar.EndToEnd.Tests.Harness;

/// <summary>
/// The planning-round host with no hand-made roadmap rows (docs/design/38, "First objective on install" [PROPOSED]): the objective is written by the real
/// <c>roadmap.first_objective</c> setup step into a real git Vault, indexed by the real Vault indexer into the host's database, before the host starts. The
/// intake and the planning round then read it through the roadmap query, exactly as on a fresh install.
/// </summary>
public sealed class FirstObjectiveFixture : PlanningRoundFixture
{
    /// <summary>The title the plan carries; its slug is the path <see cref="PlanningRoundFixture.Objective"/>.</summary>
    public const string Title = "Ship notes";

    protected override bool SeedsObjectiveRows => false;

    protected override async Task SeedObjectiveAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var repo = Path.Combine(DataRoot, "vault");
        var git = new LibGit2GitProvider();
        var indexer = new VaultIndexer(git, new VaultIndexRepository(db), new VaultStateRepository(db), new VaultCommitRepository(db), VaultAmbiguousLinkPolicy.Warn, null);
        var values = new Dictionary<string, string>
        {
            ["Memory:Vault:RepoPath"] = repo,
            ["Memory:Vault:VaultId"] = IntakeVaultId.ToString(),
            ["Memory:Vault:WriterName"] = "Bazaar",
            ["Memory:Vault:WriterEmail"] = "bazaar@bazaar.invalid",
        };
        var step = new RoadmapFirstObjectiveStep(key => values.GetValueOrDefault(key), git, new VaultIndexerCatchUp(indexer), null);
        var plan = new SetupPlan
        {
            Settings = new Dictionary<string, System.Text.Json.JsonElement>
            {
                ["roadmap.first_objective"] = System.Text.Json.JsonSerializer.SerializeToElement(Title),
                ["roadmap.first_objective_summary"] = System.Text.Json.JsonSerializer.SerializeToElement("Publish release notes for the first version."),
            },
        };
        var result = await step.ApplyAsync(plan, new SetupApplyContext("e2e", SetupEntryPath.Cli, "e2e", null, null, SetupStateSnapshot.Empty, []), ct);
        if (!result.Succeeded) throw new InvalidOperationException("The first objective step failed: " + result.Message);
    }
}
