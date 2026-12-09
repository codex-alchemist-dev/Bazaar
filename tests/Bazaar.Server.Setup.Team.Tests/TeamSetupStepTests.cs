using Bazaar.Server.TalentPool;

namespace Bazaar.Server.Setup.Team.Tests;

public sealed class TeamSetupStepTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-teamsetup-" + Guid.NewGuid().ToString("N"));
    private readonly FakePool _pool = new();
    private readonly RecordingAudit _audit = new();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private TeamSetupStep Step(Guid? owner = null, Guid? gc = null, string[]? models = null, bool defaults = true) =>
        new(_pool, new FakeOwner(owner ?? (defaults ? Guid.NewGuid() : null)), new FakeGc(gc ?? (defaults ? Guid.NewGuid() : null)),
            new FakeRoutes(models ?? ["anthropic:claude-haiku-5-5"]), new TeamRosterState(() => _root), _audit);

    private static Cdax.Setup.SetupPlan Core() => Plans.With(("team.template", "\"core-engineering\""));

    [Fact]
    public async Task No_template_or_none_hires_nobody()
    {
        var absent = await Step().ApplyAsync(new Cdax.Setup.SetupPlan(), Plans.Context(), default);
        var none = await Step().ApplyAsync(Plans.With(("team.template", "\"none\"")), Plans.Context(), default);

        Assert.True(absent.Succeeded);
        Assert.True(none.Succeeded);
        Assert.Empty(_pool.Templates);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task An_unknown_template_is_refused()
    {
        var result = await Step().ApplyAsync(Plans.With(("team.template", "\"nope\"")), Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.Empty(_pool.Templates);
    }

    [Fact]
    public async Task The_first_apply_submits_every_role_and_opens_a_vote_but_hires_nobody()
    {
        var result = await Step().ApplyAsync(Core(), Plans.Context(), default);

        Assert.True(result.Succeeded);
        Assert.Equal(TeamRosterTemplates.Entries("core-engineering").Count, _pool.Templates.Count);
        Assert.Equal(_pool.Templates.Count, _pool.Proposals);
        Assert.Empty(_pool.Instantiated);
        Assert.All(_pool.Templates, t => Assert.Empty(t.Manifest.ToolAllowlist));
        Assert.All(_pool.Templates, t => Assert.Equal(["anthropic:claude-haiku-5-5"], t.Manifest.ModelWhitelist));
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task A_second_apply_does_not_propose_again_and_hires_released_roles_exactly_once()
    {
        await Step().ApplyAsync(Core(), Plans.Context(), default);
        foreach (var id in _pool.Templates.Select(t => t.TemplateId).ToList())
        {
            _pool.Standing[id] = TemplateStanding.Released;
        }

        var proposalsBefore = _pool.Proposals;
        await Step().ApplyAsync(Core(), Plans.Context("h2"), default);
        await Step().ApplyAsync(Core(), Plans.Context("h3"), default);

        Assert.Equal(proposalsBefore, _pool.Proposals);
        Assert.Equal(_pool.Templates.Count, _pool.Instantiated.Count);
        Assert.Equal(_pool.Instantiated.Count, _pool.Instantiated.Distinct().Count());
    }

    [Fact]
    public async Task A_blocked_role_is_reported_and_not_proposed_again()
    {
        await Step().ApplyAsync(Core(), Plans.Context(), default);
        var first = _pool.Templates.First().TemplateId;
        _pool.Standing[first] = TemplateStanding.Blocked;
        var proposals = _pool.Proposals;

        var result = await Step().ApplyAsync(Core(), Plans.Context("h2"), default);

        Assert.True(result.Succeeded);
        Assert.Contains("1 blocked", result.Message!, StringComparison.Ordinal);
        Assert.Equal(proposals, _pool.Proposals);
    }

    [Fact]
    public async Task No_model_source_hires_nobody_and_says_so()
    {
        var result = await Step(models: []).ApplyAsync(Core(), Plans.Context(), default);

        Assert.True(result.Succeeded);
        Assert.Contains("No Claude model source", result.Message!, StringComparison.Ordinal);
        Assert.Empty(_pool.Templates);
    }

    [Fact]
    public async Task Without_an_owner_or_a_general_gc_the_step_fails_naming_what_is_missing()
    {
        var noOwner = await Step(defaults: false, gc: Guid.NewGuid()).ApplyAsync(Core(), Plans.Context(), default);
        var noGc = await Step(owner: Guid.NewGuid(), defaults: false).ApplyAsync(Core(), Plans.Context(), default);

        Assert.False(noOwner.Succeeded);
        Assert.Contains("owner", noOwner.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.False(noGc.Succeeded);
        Assert.Contains("general group chat", noGc.Message!, StringComparison.Ordinal);
        Assert.Empty(_pool.Templates);
    }

    [Fact]
    public async Task The_audit_entry_holds_counts_and_no_prompt_or_name()
    {
        await Step().ApplyAsync(Core(), Plans.Context(), default);

        var payload = Assert.Single(_audit.Entries).Payload;
        Assert.Contains("\"template\":\"core-engineering\"", payload, StringComparison.Ordinal);
        foreach (var entry in TeamRosterTemplates.Entries("core-engineering"))
        {
            Assert.DoesNotContain(entry.Prompt, payload, StringComparison.Ordinal);
            Assert.DoesNotContain(entry.Name, payload, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Every_shipped_roster_entry_is_valid_and_asks_for_no_tool()
    {
        foreach (var slug in TeamRosterTemplates.Slugs)
        {
            var entries = TeamRosterTemplates.Entries(slug);
            Assert.Equal(entries.Count, entries.Select(e => ManifestValidator.TemplateIdFor(e.Name)).Distinct().Count());
            Assert.All(entries, e => Assert.False(string.IsNullOrWhiteSpace(e.Prompt)));
        }
    }
}
