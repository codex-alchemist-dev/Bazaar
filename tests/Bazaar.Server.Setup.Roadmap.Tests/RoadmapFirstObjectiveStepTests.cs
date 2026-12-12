using System.Text.Json;
using Bazaar.Server.Git;
using Bazaar.Server.Vault.Git;
using Bazaar.Server.Vault.Index;
using Bazaar.Server.Vault.Markdown;
using Cdax.Setup;

namespace Bazaar.Server.Setup.Roadmap.Tests;

public sealed class RoadmapFirstObjectiveStepTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-roadmap-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _vaultId = Guid.NewGuid();

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    private sealed class FakeCatchUp : IVaultCatchUp
    {
        public int Calls;
        public Task<VaultIndexResult> CatchUpAsync(Guid vaultId, string repoPath, string headCommit, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new VaultIndexResult(headCommit, default, 0, 0, 0, []));
        }
    }

    private string? Config(string key) => key switch
    {
        "Memory:Vault:RepoPath" => Path.Combine(_root, "vault"),
        "Memory:Vault:VaultId" => _vaultId.ToString(),
        "Memory:Vault:WriterName" => "Bazaar",
        "Memory:Vault:WriterEmail" => "bazaar@bazaar.invalid",
        _ => null,
    };

    private static SetupPlan Plan(string? title, string? summary = null)
    {
        var settings = new Dictionary<string, JsonElement>();
        if (title is not null) settings["roadmap.first_objective"] = JsonSerializer.SerializeToElement(title);
        if (summary is not null) settings["roadmap.first_objective_summary"] = JsonSerializer.SerializeToElement(summary);
        return new SetupPlan { Settings = settings };
    }

    private static SetupApplyContext Context() => new("h1", SetupEntryPath.Cli, "operator-test", null, null, SetupStateSnapshot.Empty, []);

    private RoadmapFirstObjectiveStep Step(FakeCatchUp? catchUp = null, Func<string, string?>? config = null) =>
        new(config ?? Config, new LibGit2GitProvider(), catchUp ?? new FakeCatchUp(), null);

    private string Read(string relative) => File.ReadAllText(Path.Combine(_root, "vault", relative.Replace('/', Path.DirectorySeparatorChar)));

    [Fact]
    public async Task A_title_writes_a_phase_and_an_active_objective_that_the_roadmap_contract_reads()
    {
        var ct = TestContext.Current.CancellationToken;
        var catchUp = new FakeCatchUp();

        var result = await Step(catchUp).ApplyAsync(Plan("Ship the first release", "Get v1 out."), Context(), ct);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(1, catchUp.Calls);
        var objective = VaultMarkdown.Parse(Read("roadmap/objectives/ship-the-first-release.md"));
        Assert.Equal("Ship the first release", objective.FrontMatter!.Title);
        Assert.Equal("active", objective.FrontMatter.Status);
        var indexed = System.Text.Json.Nodes.JsonNode.Parse(Indexed("roadmap/objectives/ship-the-first-release.md").FrontmatterJson)!;
        Assert.Equal("objective", (string?)indexed["kind"]);
        Assert.Equal("launch", (string?)indexed["phase"]);
        Assert.Empty(indexed["depends_on"]!.AsArray());
        Assert.Equal("active", (string?)indexed["status"]);
        Assert.Contains("Get v1 out.", Read("roadmap/objectives/ship-the-first-release.md"));
        Assert.Equal("phase", (string?)System.Text.Json.Nodes.JsonNode.Parse(Indexed("roadmap/phases/launch.md").FrontmatterJson)!["kind"]);
    }

    [Fact]
    public async Task No_title_writes_nothing()
    {
        var result = await Step().ApplyAsync(Plan(null), Context(), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.False(Directory.Exists(Path.Combine(_root, "vault")));
    }

    [Fact]
    public async Task A_second_apply_keeps_the_files_and_makes_no_commit()
    {
        var ct = TestContext.Current.CancellationToken;
        await Step().ApplyAsync(Plan("Ship it"), Context(), ct);
        var git = new LibGit2GitProvider();
        var first = await git.ResolveCommitAsync(Path.Combine(_root, "vault"), "HEAD", ct);
        File.AppendAllText(Path.Combine(_root, "vault", "roadmap", "objectives", "ship-it.md"), "\nOwner edit.\n");

        var again = await Step().ApplyAsync(Plan("Ship it"), Context(), ct);

        Assert.True(again.Succeeded, again.Message);
        Assert.Equal(first, await git.ResolveCommitAsync(Path.Combine(_root, "vault"), "HEAD", ct));
        Assert.Contains("Owner edit.", Read("roadmap/objectives/ship-it.md"));
    }

    [Fact]
    public async Task A_different_title_with_the_same_slug_gets_a_number()
    {
        var ct = TestContext.Current.CancellationToken;
        await Step().ApplyAsync(Plan("Ship it!"), Context(), ct);

        await Step().ApplyAsync(Plan("Ship it?"), Context(), ct);

        Assert.True(File.Exists(Path.Combine(_root, "vault", "roadmap", "objectives", "ship-it-2.md")));
    }

    [Fact]
    public async Task A_hostile_title_is_made_safe_for_front_matter()
    {
        var ct = TestContext.Current.CancellationToken;

        var result = await Step().ApplyAsync(Plan("Do [[this]]: \"now\" # | ^ %% \\"), Context(), ct);

        Assert.True(result.Succeeded, result.Message);
        var file = Directory.GetFiles(Path.Combine(_root, "vault", "roadmap", "objectives")).Single();
        Assert.Equal("Do this now", VaultMarkdown.Parse(File.ReadAllText(file)).FrontMatter!.Title);
    }

    [Fact]
    public async Task A_vault_that_is_not_configured_fails_with_the_key_names()
    {
        var result = await Step(config: _ => null).ApplyAsync(Plan("Ship it"), Context(), TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains("Memory:Vault:RepoPath", result.Message);
    }

    // What the real indexer stores for the file (doc 38: the roadmap view finds documents by these keys).
    private Bazaar.Server.Vault.Data.VaultDocRecord Indexed(string relative) =>
        VaultDocumentParser.TryParse(_vaultId, Guid.NewGuid(), relative, Read(relative), "head", DateTimeOffset.UnixEpoch)!.Doc;
}
