using Bazaar.Contracts.Soul;
using Bazaar.Server.Souls;
using Bazaar.Server.Souls.Charter;
using Bazaar.Server.Vault.Reads;
using Bazaar.Server.Vault.Writes;
using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Souls.Tests.Charter;

/// <summary>Charter read, write and path rules, with the Vault and the Soul bindings faked in memory (docs/design/07, doc 18).</summary>
public sealed class VaultSoulCharterSourceTests
{
    private static readonly Guid _agentId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid _soulId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private const string _page = "---\nid: X\ntype: charter\ntitle: Charter\n---\n\nBody text\n";

    /// <summary>Bindings: one agent to one Soul version, or none.</summary>
    private sealed class InMemorySoulBindings : ISoulBindings
    {
        public Dictionary<Guid, SoulRef> Bound { get; } = [];

        public ValueTask<SoulRef?> ResolveAsync(Guid agentId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<SoulRef?>(Bound.TryGetValue(agentId, out var soul) ? soul : null);

        public ValueTask<bool> IsValidStampAsync(Guid agentId, SoulRef soul, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>Version chain holding the versions the test adds; other members are not used by the charter source.</summary>
    private sealed class InMemorySoulVersions : ISoulVersioning
    {
        private readonly Dictionary<(Guid SoulId, int Version), SoulVersion> _versions = [];

        public void Add(SoulVersion version) => _versions[(version.SoulId, version.Version)] = version;

        public Task<SoulVersion?> GetAsync(Guid soulId, int version, CancellationToken cancellationToken = default) =>
            Task.FromResult(_versions.TryGetValue((soulId, version), out var found) ? found : null);

        public Task<SoulVersion> AppendAsync(SoulVersionAppend append, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> GetHeadAsync(Guid soulId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<SoulVersion>> ListAsync(Guid soulId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>An in-memory Vault that stores pages written by the writer and serves them to the reader.</summary>
    private sealed class InMemoryVault : IVaultPageReader, IVaultPageWriter
    {
        public Dictionary<string, string> Pages { get; } = [];

        public List<VaultPageDraft> Drafts { get; } = [];

        public Task<string?> ReadPageAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult(Pages.TryGetValue(path, out var text) ? text : null);

        public Task<VaultPageResult> CreateOrUpdatePageAsync(VaultPageDraft draft, CancellationToken ct)
        {
            Drafts.Add(draft);
            // The Vault stores front matter around the body, as the reader expects.
            Pages[draft.Path] = $"---\nid: {draft.DocId:D}\ntype: {draft.Type}\ntitle: {draft.Title}\n---\n\n{draft.Body}\n";
            return Task.FromResult(new VaultPageResult(VaultPageOutcome.Created, string.Empty, "commit"));
        }
    }

    private static SoulVersion VersionRow(string charterSha256) =>
        new(_soulId, 1, null, charterSha256, "{}", "content", "owner", "initial", null, DateTimeOffset.UnixEpoch);

    private static VaultSoulCharterSource Source(InMemorySoulBindings bindings, InMemorySoulVersions versions, InMemoryVault vault) =>
        new(bindings, versions, vault);

    [Fact]
    public async Task Bound_agent_with_matching_hash_gets_the_charter_body_without_front_matter()
    {
        var bindings = new InMemorySoulBindings();
        bindings.Bound[_agentId] = new SoulRef(_soulId, 1);
        var versions = new InMemorySoulVersions();
        versions.Add(VersionRow(SoulCharterHash.Compute("Body text")));
        var vault = new InMemoryVault();
        vault.Pages[SoulCharterHash.PathFor(_agentId)] = _page;

        var text = await Source(bindings, versions, vault).ReadCharterAsync(_agentId, TestContext.Current.CancellationToken);

        Assert.Equal("Body text", text);
    }

    [Fact]
    public async Task Agent_without_a_binding_has_no_charter()
    {
        var vault = new InMemoryVault();
        vault.Pages[SoulCharterHash.PathFor(_agentId)] = _page;

        var text = await Source(new InMemorySoulBindings(), new InMemorySoulVersions(), vault)
            .ReadCharterAsync(_agentId, TestContext.Current.CancellationToken);

        Assert.Null(text);
    }

    [Fact]
    public async Task Bound_agent_with_no_charter_page_has_no_charter()
    {
        var bindings = new InMemorySoulBindings();
        bindings.Bound[_agentId] = new SoulRef(_soulId, 1);
        var versions = new InMemorySoulVersions();
        versions.Add(VersionRow(SoulCharterHash.Compute("Body text")));

        var text = await Source(bindings, versions, new InMemoryVault()).ReadCharterAsync(_agentId, TestContext.Current.CancellationToken);

        Assert.Null(text);
    }

    [Fact]
    public async Task Charter_file_that_does_not_match_the_recorded_hash_throws()
    {
        var bindings = new InMemorySoulBindings();
        bindings.Bound[_agentId] = new SoulRef(_soulId, 1);
        var versions = new InMemorySoulVersions();
        versions.Add(VersionRow(SoulCharterHash.Compute("Different text")));
        var vault = new InMemoryVault();
        vault.Pages[SoulCharterHash.PathFor(_agentId)] = _page;

        await Assert.ThrowsAsync<SoulCharterIntegrityException>(
            () => Source(bindings, versions, vault).ReadCharterAsync(_agentId, TestContext.Current.CancellationToken).AsTask());
    }

    [Fact]
    public async Task Writer_writes_the_charter_page_under_the_agent_path_and_returns_its_hash()
    {
        var vault = new InMemoryVault();
        var writer = new VaultSoulCharterWriter(vault);

        var hash = await writer.WriteCharterAsync(_agentId, "Body text", "owner", TestContext.Current.CancellationToken);

        var draft = Assert.Single(vault.Drafts);
        Assert.Equal($"agents/{_agentId:D}/charter.md", draft.Path);
        Assert.Equal("charter", draft.Type);
        Assert.Equal("Body text", draft.Body);
        Assert.Equal(SoulCharterHash.Compute("Body text"), hash);
    }

    [Fact]
    public async Task Text_written_by_the_writer_reads_back_unchanged_through_the_source()
    {
        var vault = new InMemoryVault();
        var charterText = "Line one\r\nLine two\n";
        var hash = await new VaultSoulCharterWriter(vault).WriteCharterAsync(_agentId, charterText, "owner", TestContext.Current.CancellationToken);

        var bindings = new InMemorySoulBindings();
        bindings.Bound[_agentId] = new SoulRef(_soulId, 1);
        var versions = new InMemorySoulVersions();
        versions.Add(VersionRow(hash));

        var read = await Source(bindings, versions, vault).ReadCharterAsync(_agentId, TestContext.Current.CancellationToken);

        Assert.Equal(SoulCharterHash.Normalize(charterText), read);
        Assert.Equal("Line one\nLine two", read);
    }

    [Fact]
    public void PathFor_uses_the_agents_folder_and_the_dashed_guid()
    {
        Assert.Equal($"agents/{_agentId:D}/charter.md", SoulCharterHash.PathFor(_agentId));
        Assert.Equal("agents/22222222-2222-2222-2222-222222222222/charter.md", SoulCharterHash.PathFor(_agentId));
    }
}
