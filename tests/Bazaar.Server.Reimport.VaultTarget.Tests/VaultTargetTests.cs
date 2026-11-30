using Bazaar.Server.Vault.Writes;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Reimport.VaultTarget.Tests;

/// <summary>
/// The Vault re-import target and merger (doc 76 section 6.5). The writer and the repository are fakes that model what the real ones do for
/// these tests: a branch is cut at a base commit, and the writer merges it into the head or reports overlapping paths.
/// </summary>
public sealed class VaultTargetTests
{
    private static readonly Principal _owner = Principal.User("owner");
    private static readonly ReimportAttribution _via = new(Guid.Parse("66666666-6666-6666-6666-666666666666"));
    private const string _path = "notes/plan.md";

    private sealed class FakeRepo : IVaultImportBranches
    {
        public string Head { get; set; } = "head1";

        public Dictionary<(string Commit, string Path), string> Files { get; } = [];

        public List<(string Branch, string Base, string Path, string Content, Principal Author, string Message)> Branches { get; } = [];

        public ValueTask<string> HeadAsync(CancellationToken ct) => ValueTask.FromResult(Head);

        public ValueTask<string?> ReadAtAsync(string commit, string path, CancellationToken ct) =>
            ValueTask.FromResult(Files.TryGetValue((commit, path), out var text) ? text : null);

        public ValueTask<string> CreateImportBranchAsync(string branch, string baseCommit, string path, string content, Principal author, string message, CancellationToken ct)
        {
            Branches.Add((branch, baseCommit, path, content, author, message));
            var tip = "tip" + Branches.Count;
            Files[(tip, path)] = content;
            return ValueTask.FromResult(tip);
        }
    }

    private sealed class FakeWriter(FakeRepo repo) : IVaultWriter
    {
        public VaultEditResult? Next { get; set; }

        public List<VaultEditRequest> Requests { get; } = [];

        public Task<VaultEditResult> SubmitAsync(VaultEditRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(Next ?? new VaultEditResult(VaultEditOutcome.Merged, repo.Head, "merged1", [], null));
        }

        public Task<VaultEditResult> CreateDecisionAsync(DecisionDraft draft, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Policy(params string[] guarded) : IVaultMergePolicy
    {
        public HashSet<string> Approved { get; } = [];

        public bool RequiresOwnerApproval(string path) => guarded.Any(g => path.StartsWith(g, StringComparison.Ordinal));

        public ValueTask<bool> IsApprovedAsync(Guid sessionId, string path, CancellationToken ct) => ValueTask.FromResult(Approved.Contains(path));
    }

    private static (VaultFileTarget Target, VaultImportMerger Merger, FakeRepo Repo, FakeWriter Writer) Rig(IVaultMergePolicy? policy = null)
    {
        var repo = new FakeRepo();
        var writer = new FakeWriter(repo);
        var merger = new VaultImportMerger(writer, repo, policy ?? new Policy());
        return (new VaultFileTarget(merger, repo), merger, repo, writer);
    }

    private static Dictionary<string, string?> Content(string? text) => new(StringComparer.Ordinal) { ["content"] = text };

    [Fact]
    public void The_target_declares_git_merge_mode_and_offers_no_manual_value()
    {
        var (target, _, _, _) = Rig();

        Assert.Equal("vault_file", target.Kind);
        Assert.Equal(TargetWriteMode.GitMerge, target.Mode);
        Assert.DoesNotContain(ConflictChoice.ManualValue, target.ConflictChoices);
    }

    [Fact]
    public async Task Ours_is_the_file_text_at_the_head_and_a_missing_file_is_empty()
    {
        var (target, _, repo, _) = Rig();
        repo.Files[("head1", _path)] = "# Plan\n";

        Assert.Equal("# Plan\n", (await target.ReadOursAsync(_path, CancellationToken.None))["content"]);
        Assert.Empty(await target.ReadOursAsync("notes/other.md", CancellationToken.None));
        Assert.Empty(await target.ReadOursAsync("../escape.md", CancellationToken.None));
    }

    [Fact]
    public async Task A_change_is_cut_on_an_import_branch_and_merged_through_the_vault_writer_as_the_acting_principal()
    {
        var (target, _, repo, writer) = Rig();

        var result = await target.ApplyAsync(_path, Content("# New\n"), _owner, _via, CancellationToken.None);

        Assert.True(result.Ok, result.ErrorCode);
        Assert.Equal("merged1", result.NewVersion);
        var branch = Assert.Single(repo.Branches);
        Assert.Equal("head1", branch.Base);
        Assert.Equal(_path, branch.Path);
        Assert.Equal("# New\n", branch.Content);
        Assert.Equal(_owner, branch.Author);
        Assert.StartsWith("import/" + _via.SessionId.ToString("N") + "/", branch.Branch, StringComparison.Ordinal);
        var request = Assert.Single(writer.Requests);
        Assert.Equal(branch.Branch, request.Branch);
        Assert.Equal("head1", request.BaseCommit);
        Assert.Equal("user:owner", request.AgentId);
        Assert.Contains(request.ExtraTrailers!, t => t.Key == "Bazaar-Via" && t.Value == _via.Via);
    }

    [Fact]
    public async Task Overlapping_edits_keep_the_branch_and_return_one_conflict_row_with_three_blob_ids()
    {
        var (_, merger, repo, writer) = Rig();
        repo.Files[("base0", _path)] = "line\n";
        repo.Files[("head1", _path)] = "line ours\n";
        writer.Next = new VaultEditResult(VaultEditOutcome.Conflicted, "head1", "head1", [_path], null);

        var outcome = await merger.MergeAsync(_via.SessionId, _path, "base0", "line theirs\n", _owner, _via, CancellationToken.None);

        Assert.Equal(VaultMergeStatus.Conflicted, outcome.Status);
        Assert.Null(outcome.NewHead);
        var conflict = Assert.Single(outcome.Conflicts);
        Assert.Equal("vault_file", conflict.TargetKind);
        Assert.Equal(_path, conflict.TargetId);
        Assert.Equal(_path, conflict.Field);
        Assert.Equal(VaultImportMerger.BlobId("line\n"), conflict.Base);
        Assert.Equal(VaultImportMerger.BlobId("line ours\n"), conflict.Ours);
        Assert.Equal(VaultImportMerger.BlobId("line theirs\n"), conflict.Theirs);
        Assert.Equal(3, new[] { conflict.Base, conflict.Ours, conflict.Theirs }.Distinct().Count());
        Assert.Single(repo.Branches);
    }

    [Fact]
    public async Task The_target_reports_a_merge_conflict_as_data_naming_the_kept_branch()
    {
        var (target, _, repo, writer) = Rig();
        repo.Files[("head1", _path)] = "a\n";
        writer.Next = new VaultEditResult(VaultEditOutcome.Conflicted, "head1", "head1", [_path], null);

        var result = await target.ApplyAsync(_path, Content("b\n"), _owner, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(VaultFileTarget.Conflict, result.ErrorCode);
        Assert.Contains("import/", result.ErrorDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_path_under_the_merge_approval_list_waits_for_the_owner_even_when_the_merge_would_be_clean()
    {
        var policy = new Policy("company/Constitution.md");
        var (target, _, repo, writer) = Rig(policy);

        var waiting = await target.ApplyAsync("company/Constitution.md", Content("# Law\n"), _owner, _via, CancellationToken.None);

        Assert.False(waiting.Ok);
        Assert.Equal(VaultFileTarget.ApprovalRequired, waiting.ErrorCode);
        Assert.Empty(repo.Branches);
        Assert.Empty(writer.Requests);

        policy.Approved.Add("company/Constitution.md");
        var approved = await target.ApplyAsync("company/Constitution.md", Content("# Law\n"), _owner, _via, CancellationToken.None);

        Assert.True(approved.Ok, approved.ErrorCode);
        Assert.Single(writer.Requests);
    }

    [Fact]
    public async Task A_frozen_decision_refusal_from_the_writer_is_returned_as_data()
    {
        var (target, _, _, writer) = Rig();
        writer.Next = new VaultEditResult(VaultEditOutcome.Refused, "head1", "head1", ["decisions/0001-x.md"], null);

        var result = await target.ApplyAsync("decisions/0001-x.md", Content("changed\n"), _owner, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(VaultFileTarget.Refused, result.ErrorCode);
    }

    [Theory]
    [InlineData("../escape.md")]
    [InlineData("/abs.md")]
    [InlineData("a\\b.md")]
    [InlineData("notes.txt")]
    [InlineData(".git/x.md")]
    public async Task An_unsafe_path_is_never_written_or_branched(string path)
    {
        var (target, _, repo, writer) = Rig();

        Assert.False(await target.IsWritableAsync(path, CancellationToken.None));
        var result = await target.ApplyAsync(path, Content("x"), _owner, _via, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Empty(repo.Branches);
        Assert.Empty(writer.Requests);
    }

    [Fact]
    public async Task A_missing_content_or_an_extra_field_is_refused_and_never_clears()
    {
        var (target, _, repo, _) = Rig();

        Assert.Equal(VaultFileTarget.UnsupportedField, (await target.ApplyAsync(_path, Content(null), _owner, _via, CancellationToken.None)).ErrorCode);
        var extra = new Dictionary<string, string?> { ["content"] = "x", ["title"] = "y" };
        Assert.Equal(VaultFileTarget.UnsupportedField, (await target.ApplyAsync(_path, extra, _owner, _via, CancellationToken.None)).ErrorCode);
        Assert.Empty(repo.Branches);
    }

    [Fact]
    public async Task Without_a_writer_or_repository_nothing_is_writable_and_nothing_is_written()
    {
        var merger = new VaultImportMerger(null, null, new Policy());
        var target = new VaultFileTarget(merger, null);

        Assert.False(await target.IsWritableAsync(_path, CancellationToken.None));
        var result = await target.ApplyAsync(_path, Content("x"), _owner, _via, CancellationToken.None);
        Assert.Equal(VaultFileTarget.Unavailable, result.ErrorCode);
        Assert.Empty(await target.ReadOursAsync(_path, CancellationToken.None));
    }

    [Fact]
    public async Task The_default_policy_fails_closed_for_every_path()
    {
        var repo = new FakeRepo();
        var writer = new FakeWriter(repo);
        var merger = new VaultImportMerger(writer, repo, new FailClosedVaultMergePolicy());

        var outcome = await merger.MergeAsync(_via.SessionId, _path, "head1", "x\n", _owner, _via, CancellationToken.None);

        Assert.Equal(VaultMergeStatus.ApprovalRequired, outcome.Status);
        Assert.Empty(writer.Requests);
    }

    [Fact]
    public void The_blob_id_matches_what_git_computes_and_a_missing_file_has_none()
    {
        // `printf 'hello\n' | git hash-object --stdin`
        Assert.Equal("ce013625030ba8dba906f756967f9e9ca394464a", VaultImportMerger.BlobId("hello\n"));
        Assert.Null(VaultImportMerger.BlobId(null));
    }

    [Fact]
    public void Branch_names_are_per_session_and_per_file()
    {
        var a = VaultImportMerger.BranchName(_via.SessionId, "a.md");

        Assert.Equal(a, VaultImportMerger.BranchName(_via.SessionId, "a.md"));
        Assert.NotEqual(a, VaultImportMerger.BranchName(_via.SessionId, "b.md"));
        Assert.NotEqual(a, VaultImportMerger.BranchName(Guid.NewGuid(), "a.md"));
    }

    [Fact]
    public async Task The_module_registers_a_target_that_writes_nothing_until_the_vault_is_bound()
    {
        var services = new ServiceCollection();
        new ReimportVaultTargetComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var target = Assert.Single(provider.GetServices<IReimportTarget>());

        Assert.Equal("vault_file", target.Kind);
        Assert.False(await target.IsWritableAsync(_path, CancellationToken.None));
    }

    [Fact]
    public void The_module_manifest_is_a_provider_that_depends_on_reimport_and_vault_and_is_off_by_default()
    {
        var manifest = ReimportVaultTargetComponent.ManifestDefinition;

        Assert.Equal("reimport-vault-target", manifest.Id);
        Assert.Equal(ComponentKind.Provider, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["reimport", "vault"], manifest.DependsOn);
        Assert.Equal(["reimport-target:vault_file"], manifest.Provides);
    }
}
