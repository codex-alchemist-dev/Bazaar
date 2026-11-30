using Bazaar.Server.Souls.Judgments;
using Bazaar.Server.Vault.Writes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Souls.Tests.Judgments;

/// <summary>The Vault-backed decision file writer (docs/design/18 "Write path" item 8, docs/design/07 "Auditable judgments").</summary>
public sealed class VaultDecisionFileWriterTests
{
    [Fact]
    public async Task Hands_the_vault_a_decision_draft_and_returns_the_path_it_numbered()
    {
        var vault = new FakeVaultWriter();
        var file = JudgmentDecisionFile.Build(JudgmentFixtures.Record(title: "Promote Ada: reviewer #1"));

        var receipt = await new VaultDecisionFileWriter(vault).WriteAsync(file, TestContext.Current.CancellationToken);

        var draft = Assert.Single(vault.Drafts);
        Assert.Equal(file.DecisionId, draft.DocId);
        Assert.Equal(file.Slug, draft.Slug);
        Assert.Equal(JudgmentFixtures.AgentId.ToString("D"), draft.AgentId);
        Assert.Equal("Promote Ada reviewer 1", draft.Title);
        Assert.DoesNotContain("---", draft.Body);
        Assert.Contains("## Reasoning", draft.Body);
        Assert.Contains("- soul_id: " + JudgmentFixtures.SoulId.ToString("D"), draft.Body);
        Assert.Equal(1, receipt.Number);
        Assert.Equal($"decisions/0001-{file.Slug}.md", receipt.Path);
    }

    [Fact]
    public async Task A_repeat_returns_the_same_receipt()
    {
        var vault = new FakeVaultWriter();
        var writer = new VaultDecisionFileWriter(vault);
        var file = JudgmentDecisionFile.Build(JudgmentFixtures.Record());

        var first = await writer.WriteAsync(file, TestContext.Current.CancellationToken);
        var second = await writer.WriteAsync(file, TestContext.Current.CancellationToken);

        Assert.Equal(first, second);
        Assert.Single(vault.Drafts);
    }

    [Fact]
    public async Task Without_a_vault_the_write_fails_loudly()
    {
        var file = JudgmentDecisionFile.Build(JudgmentFixtures.Record());
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new VaultDecisionFileWriter(null).WriteAsync(file, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_souls_component_registers_the_vault_writer_so_the_judgment_writer_resolves_without_a_vault()
    {
        var services = new ServiceCollection();
        new SoulsComponent().AddServices(services, new ConfigurationBuilder().Build());
        // The GC log poster needs the GC log writer, which the host composes; the last registration wins.
        services.AddSingleton<IGcJudgmentPoster, FakeGcJudgmentPoster>();
        // The component's other ports (revokers, ledger) are host-provided; only the judgment path is checked here.
        using var provider = services.BuildServiceProvider();

        Assert.IsType<VaultDecisionFileWriter>(provider.GetRequiredService<IDecisionFileWriter>());
        Assert.NotNull(provider.GetRequiredService<JudgmentWriter>());
    }

    private sealed class FakeVaultWriter : IVaultWriter
    {
        private readonly Dictionary<Guid, int> _numbers = [];

        public List<DecisionDraft> Drafts { get; } = [];

        public Task<VaultEditResult> SubmitAsync(VaultEditRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<VaultEditResult> CreateDecisionAsync(DecisionDraft draft, CancellationToken ct)
        {
            if (_numbers.TryGetValue(draft.DocId, out var existing))
                return Task.FromResult(new VaultEditResult(VaultEditOutcome.UpToDate, "a", "a", [], existing));
            Drafts.Add(draft);
            var number = _numbers.Count + 1;
            _numbers[draft.DocId] = number;
            return Task.FromResult(new VaultEditResult(VaultEditOutcome.Merged, "a", "b", [], number));
        }
    }
}
