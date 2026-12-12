using Bazaar.Server.TalentPool;

namespace Bazaar.Server.Setup.Team.Tests;

public sealed class TeamSetupStepTests : IDisposable
{
    private const string _vault = "0198a000-0000-7000-8000-000000000042";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-teamsetup-" + Guid.NewGuid().ToString("N"));
    private readonly FakePool _pool = new();
    private readonly FakeApproval _approval = new();
    private readonly FakeProjects _projects = new();
    private readonly RecordingAudit _audit = new();
    private readonly Guid _owner = Guid.NewGuid();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    public TeamSetupStepTests() => _pool.Approval = _approval;

    private TeamSetupStep Step(bool owner = true, string[]? models = null, bool stores = true, string? vault = _vault) =>
        new(_pool, new FakeOwner(owner ? _owner : null), new FakeRoutes(models ?? ["anthropic:claude-haiku-5-5"]), new TeamRosterState(() => _root),
            stores ? _approval : null, stores ? _projects : null, () => _root, key => key == "Memory:Vault:VaultId" ? vault : null, _audit);

    private readonly FakeRoleWriter _roles = new();

    private TeamSetupStep RoleStep() =>
        new(_pool, new FakeOwner(_owner), new FakeRoutes("anthropic:claude-haiku-5-5"), new TeamRosterState(() => _root),
            _approval, _projects, () => _root, _ => _vault, _audit, roles: _roles);

    private static Cdax.Setup.SetupPlan Core(bool intake = false) =>
        Plans.With(("team.template", "\"core-engineering\""), ("team.intake", intake ? "true" : "false"));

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
    public async Task The_owner_hires_every_role_directly_and_no_vote_is_opened()
    {
        var result = await Step().ApplyAsync(Core(), Plans.Context(), default);

        var roles = TeamRosterTemplates.Entries("core-engineering").Count;
        Assert.True(result.Succeeded);
        Assert.Equal(roles, _pool.Templates.Count);
        Assert.Equal(roles, _pool.Instantiated.Count);
        Assert.Equal(0, _pool.Proposals);
        Assert.All(_pool.Owners, o => Assert.Equal(_owner.ToString("D"), o));
        Assert.All(_pool.Templates, t => Assert.Empty(t.Manifest.ToolAllowlist));
        Assert.All(_pool.Templates, t => Assert.Equal(["anthropic:claude-haiku-5-5"], t.Manifest.ModelWhitelist));

        // No intake and no work loop: the file holds only the switch that turns the optional grant routes on, so the owner can sign tool grants (doc 45 section 1.15a).
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(IntakeHostConfig.PathFor(_root)));
        Assert.True(json.RootElement.GetProperty("Cdax").GetProperty("Modules").GetProperty("talent-pool-http").GetProperty("Enabled").GetBoolean());
        Assert.False(json.RootElement.TryGetProperty("Bazaar", out _));
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task A_hired_roster_agent_gets_the_roster_role_name_as_its_role()
    {
        await RoleStep().ApplyAsync(Core(), Plans.Context(), default);

        foreach (var entry in TeamRosterTemplates.Entries("core-engineering"))
        {
            Assert.Equal(entry.Name, _roles.Roles[FakePool.AgentIdFor(ManifestValidator.TemplateIdFor(entry.Name))]);
        }
    }

    [Fact]
    public async Task A_role_already_set_is_not_overwritten_and_a_failing_writer_does_not_fail_the_hire()
    {
        var architect = FakePool.AgentIdFor(ManifestValidator.TemplateIdFor("Architect"));
        _roles.Roles[architect] = "Owner chose this";

        var result = await RoleStep().ApplyAsync(Core(), Plans.Context(), default);

        Assert.True(result.Succeeded);
        Assert.Equal("Owner chose this", _roles.Roles[architect]);

        _roles.Throw = true;
        var other = new TeamSetupStepTests();
        var failing = new TeamSetupStep(other._pool, new FakeOwner(other._owner), new FakeRoutes("anthropic:claude-haiku-5-5"), new TeamRosterState(() => other._root),
            other._approval, other._projects, () => other._root, _ => _vault, other._audit, roles: _roles);
        Assert.True((await failing.ApplyAsync(Core(), Plans.Context(), default)).Succeeded);
        Assert.Equal(other._pool.Templates.Count, other._pool.Instantiated.Count);
        other.Dispose();
    }

    [Fact]
    public async Task A_second_apply_hires_nobody_twice()
    {
        await Step().ApplyAsync(Core(), Plans.Context(), default);
        await Step().ApplyAsync(Core(), Plans.Context("h2"), default);

        Assert.Equal(_pool.Templates.Count, _pool.Instantiated.Count);
        Assert.Equal(_pool.Instantiated.Count, _pool.Instantiated.Distinct().Count());
    }

    [Fact]
    public async Task A_refused_role_is_counted_and_does_not_stop_the_others()
    {
        _pool.RefuseFor = "reviewer";

        var result = await Step().ApplyAsync(Core(), Plans.Context(), default);

        Assert.True(result.Succeeded);
        Assert.Contains("1 refused", result.Message!, StringComparison.Ordinal);
        Assert.Equal(_pool.Templates.Count - 1, _pool.Instantiated.Count);
    }

    [Fact]
    public async Task Intake_wires_the_project_and_vault_but_the_architect_waits_for_the_owners_signature()
    {
        var result = await Step().ApplyAsync(Core(intake: true), Plans.Context(), default);

        var roles = TeamRosterTemplates.Entries("core-engineering").Count;
        Assert.True(result.Succeeded);
        Assert.Contains("1 waiting for your device signature", result.Message!, StringComparison.Ordinal);
        Assert.Equal(roles - 1, _pool.Instantiated.Count);
        Assert.DoesNotContain("architect", _pool.Instantiated);
        Assert.Empty(_approval.Approved);
        var architect = Assert.Single(_pool.Templates, t => t.Manifest.ToolAllowlist.Count > 0);
        Assert.Equal(["kanban.create_task"], architect.Manifest.ToolAllowlist);
        Assert.Contains(architect.HireKey, _pool.Released);
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(IntakeHostConfig.PathFor(_root)));
        var intake = json.RootElement.GetProperty("Bazaar").GetProperty("Intake");
        Assert.Equal(_projects.ProjectId.ToString("D"), intake.GetProperty("ProjectId").GetString());
        Assert.Equal(_vault, intake.GetProperty("VaultId").GetString());
        Assert.False(json.RootElement.GetProperty("Bazaar").TryGetProperty("Planning", out _));
        Assert.True(json.RootElement.GetProperty("Cdax").GetProperty("Modules").GetProperty("talent-pool-http").GetProperty("Enabled").GetBoolean());
        var dispatch = json.RootElement.GetProperty("Bazaar").GetProperty("Dispatch");
        Assert.True(dispatch.GetProperty("Enabled").GetBoolean());
        Assert.Equal(_projects.ProjectId.ToString("D"), Assert.Single(dispatch.GetProperty("ProjectIds").EnumerateArray()).GetString());
        Assert.Contains("\"waitingForSignature\":1", Assert.Single(_audit.Entries).Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task After_the_owner_signs_applying_again_hires_the_architect_once()
    {
        await Step().ApplyAsync(Core(intake: true), Plans.Context(), default);
        var architect = _pool.Templates.Single(t => t.Manifest.ToolAllowlist.Count > 0);
        _approval.Approved.Add(architect.HireKey);

        var again = await Step().ApplyAsync(Core(intake: true), Plans.Context("h2"), default);
        await Step().ApplyAsync(Core(intake: true), Plans.Context("h3"), default);

        Assert.DoesNotContain("waiting", again.Message!, StringComparison.Ordinal);
        Assert.Equal(_pool.Templates.Count, _pool.Instantiated.Count);
        Assert.Equal(_pool.Instantiated.Count, _pool.Instantiated.Distinct().Count());
    }

    private static Cdax.Setup.SetupPlan WorkLoop(bool intake = false) =>
        Plans.With(("team.template", "\"core-engineering\""), ("team.intake", intake ? "true" : "false"), ("team.work_loop", "true"));

    [Fact]
    public async Task Work_loop_asks_each_role_for_its_part_of_the_bundle_and_writes_the_ryusei_project_without_intake()
    {
        var result = await Step().ApplyAsync(WorkLoop(), Plans.Context(), default);

        Assert.True(result.Succeeded);
        Assert.Empty(_pool.Instantiated);
        Assert.All(_pool.Templates, t => Assert.True(ToolBundleCatalog.Covers(ToolBundleCatalog.WorkLoop, t.Manifest.ToolAllowlist), t.Manifest.Name));
        var backend = Assert.Single(_pool.Templates, t => t.Manifest.Name == "Backend Engineer");
        Assert.Contains("kanban.transition", backend.Manifest.ToolAllowlist);
        Assert.Contains("ryusei.schedule", backend.Manifest.ToolAllowlist);
        Assert.Contains("git_push_draft_pr", backend.Manifest.ToolAllowlist);
        Assert.DoesNotContain("shell", backend.Manifest.ToolAllowlist);
        Assert.DoesNotContain("kanban.create_task", backend.Manifest.ToolAllowlist);
        var reviewer = Assert.Single(_pool.Templates, t => t.Manifest.Name == "Reviewer");
        Assert.DoesNotContain("edit", reviewer.Manifest.ToolAllowlist);
        Assert.Empty(_approval.Approved);
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(IntakeHostConfig.PathFor(_root)));
        var bazaar = json.RootElement.GetProperty("Bazaar");
        Assert.Equal(_projects.ProjectId.ToString("D"), bazaar.GetProperty("Ryusei").GetProperty("ProjectId").GetString());

        // The chat tools of the bundle are held by every role and the module that offers them is switched on (doc 93 section 10).
        Assert.True(bazaar.GetProperty("TeamChat").GetProperty("Enabled").GetBoolean());
        Assert.All(_pool.Templates, t => Assert.Subset(t.Manifest.ToolAllowlist.ToHashSet(), new HashSet<string> { "gc.start", "gc.ping", "kanban.hand_off" }));
        Assert.False(bazaar.TryGetProperty("Intake", out _));
        Assert.False(bazaar.TryGetProperty("Planning", out _));

        // The work loop also turns on Revive and Dispatch for the company project (doc 45 section 1.15a, doc 12).
        foreach (var section in new[] { "Revive", "Dispatch", "PeerReview" })
        {
            Assert.True(bazaar.GetProperty(section).GetProperty("Enabled").GetBoolean());
            Assert.Equal(_projects.ProjectId.ToString("D"), bazaar.GetProperty(section).GetProperty("ProjectIds")[0].GetString());
        }
    }

    [Fact]
    public async Task After_the_bundle_is_signed_applying_again_hires_the_roster()
    {
        await Step().ApplyAsync(WorkLoop(), Plans.Context(), default);
        foreach (var t in _pool.Templates)
        {
            _approval.Approved.Add(t.HireKey);
        }

        await Step().ApplyAsync(WorkLoop(), Plans.Context("h2"), default);

        Assert.Equal(_pool.Templates.Count, _pool.Instantiated.Count);
    }

    [Fact]
    public async Task Work_loop_with_intake_gives_the_architect_both_lists_without_duplicates()
    {
        await Step().ApplyAsync(WorkLoop(intake: true), Plans.Context(), default);

        var architect = Assert.Single(_pool.Templates, t => t.Manifest.Name == "Architect");
        Assert.Equal(architect.Manifest.ToolAllowlist.Count, architect.Manifest.ToolAllowlist.Distinct().Count());
        Assert.Contains("kanban.create_task", architect.Manifest.ToolAllowlist);
        Assert.Contains("ryusei.list", architect.Manifest.ToolAllowlist);
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(IntakeHostConfig.PathFor(_root)));
        Assert.True(json.RootElement.GetProperty("Bazaar").TryGetProperty("Intake", out _));
        Assert.True(json.RootElement.GetProperty("Bazaar").GetProperty("Planning").GetProperty("Enabled").GetBoolean());
        var roles = json.RootElement.GetProperty("Bazaar").GetProperty("Planning").GetProperty("ParticipantRoles").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(["Backend Engineer", "Test Engineer", "Reviewer"], roles);
        var eligible = json.RootElement.GetProperty("Bazaar").GetProperty("Dispatch").GetProperty("EligibleRoles").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Equal(roles, eligible);
    }

    [Fact]
    public async Task Intake_without_a_vault_or_the_stores_hires_nobody()
    {
        var noVault = await Step(vault: null).ApplyAsync(Core(intake: true), Plans.Context(), default);
        var noStores = await Step(stores: false).ApplyAsync(Core(intake: true), Plans.Context(), default);

        Assert.False(noVault.Succeeded);
        Assert.Contains("Memory:Vault:VaultId", noVault.Message!, StringComparison.Ordinal);
        Assert.False(noStores.Succeeded);
        Assert.Empty(_pool.Templates);
        Assert.False(File.Exists(IntakeHostConfig.PathFor(_root)));
    }

    [Fact]
    public async Task Rollback_removes_the_intake_file_it_wrote()
    {
        var step = Step();
        await step.ApplyAsync(Core(intake: true), Plans.Context("a"), default);
        Assert.True(File.Exists(IntakeHostConfig.PathFor(_root)));

        await step.RollbackAsync(Core(intake: true), Plans.Context("a"), default);

        Assert.False(File.Exists(IntakeHostConfig.PathFor(_root)));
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
    public async Task Without_an_owner_the_step_fails_and_hires_nobody()
    {
        var result = await Step(owner: false).ApplyAsync(Core(), Plans.Context(), default);

        Assert.False(result.Succeeded);
        Assert.Contains("owner", result.Message!, StringComparison.OrdinalIgnoreCase);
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
    public void Only_the_architect_asks_for_a_tool_and_only_with_intake()
    {
        var entries = TeamRosterTemplates.Entries("core-engineering");

        Assert.Equal(entries.Count, entries.Select(e => ManifestValidator.TemplateIdFor(e.Name)).Distinct().Count());
        Assert.All(entries, e => Assert.Empty(e.Tools(intake: false)));
        Assert.Equal(["Architect"], entries.Where(e => e.Tools(intake: true).Count > 0).Select(e => e.Name));
    }
}

public sealed class TeamHireCompleterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-teamcomplete-" + Guid.NewGuid().ToString("N"));
    private readonly FakePool _pool = new();
    private readonly FakeApproval _approval = new();
    private readonly RecordingAudit _audit = new();
    private readonly TeamRosterState _state;

    public TeamHireCompleterTests()
    {
        _pool.Approval = _approval;
        _state = new TeamRosterState(() => _root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private TeamSetupStep Step() =>
        new(_pool, new FakeOwner(Guid.NewGuid()), new FakeRoutes("anthropic:claude-haiku-5-5"), _state, _approval, new FakeProjects(), () => _root,
            key => key == "Memory:Vault:VaultId" ? "0198a000-0000-7000-8000-000000000042" : null, _audit);

    private TeamHireCompleter Completer() => new(_pool, _state, _audit);

    private static Cdax.Setup.SetupPlan Plan() => Plans.With(("team.template", "\"core-engineering\""), ("team.intake", "true"));

    private async Task<string> ParkArchitectAsync()
    {
        await Step().ApplyAsync(Plan(), Plans.Context(), default);
        var architect = _pool.Templates.Single(t => t.Manifest.ToolAllowlist.Count > 0);
        Assert.Contains(architect.HireKey, _state.LoadPending());
        return architect.HireKey;
    }

    [Fact]
    public async Task The_signed_grant_completes_the_parked_hire_once_and_leaves_no_pending_key()
    {
        var key = await ParkArchitectAsync();
        _approval.Approved.Add(key);
        var (id, version) = (key.Split('@')[0], int.Parse(key.Split('@')[1], System.Globalization.CultureInfo.InvariantCulture));

        await Completer().OnApprovedAsync(id, version, "owner-1", default);
        await Completer().OnApprovedAsync(id, version, "owner-1", default);

        Assert.Equal(1, _pool.Instantiated.Count(i => i == id));
        Assert.Equal("owner-1", _pool.Owners.Last());
        Assert.Contains(key, _state.Load());
        Assert.Empty(_state.LoadPending());
        Assert.Single(_audit.Entries, e => e.Kind == TeamHireCompleter.AuditKind);
        // A later apply finds it hired and hires nothing more.
        await Step().ApplyAsync(Plan(), Plans.Context("h2"), default);
        Assert.Equal(_pool.Templates.Count, _pool.Instantiated.Count);
        Assert.Equal(_pool.Instantiated.Count, _pool.Instantiated.Distinct().Count());
    }

    [Fact]
    public async Task The_completed_hire_gets_the_template_name_as_its_role_and_keeps_an_existing_role()
    {
        var roles = new FakeRoleWriter();
        var key = await ParkArchitectAsync();
        _approval.Approved.Add(key);
        var (id, version) = (key.Split('@')[0], int.Parse(key.Split('@')[1], System.Globalization.CultureInfo.InvariantCulture));

        await new TeamHireCompleter(_pool, _state, _audit, roles: roles).OnApprovedAsync(id, version, "owner-1", default);

        Assert.Equal("Architect", roles.Roles[FakePool.AgentIdFor(id)]);

        // A second completion is a no-op, and a role set meanwhile is never replaced.
        roles.Roles[FakePool.AgentIdFor(id)] = "Lead";
        await new TeamHireCompleter(_pool, _state, _audit, roles: roles).OnApprovedAsync(id, version, "owner-1", default);
        Assert.Equal("Lead", roles.Roles[FakePool.AgentIdFor(id)]);
    }

    [Fact]
    public async Task A_grant_for_a_template_the_step_never_parked_is_ignored()
    {
        await ParkArchitectAsync();
        var before = _pool.Instantiated.Count;

        await Completer().OnApprovedAsync("some-marketplace-agent", 1, "owner-1", default);

        Assert.Equal(before, _pool.Instantiated.Count);
        Assert.Single(_state.LoadPending());
    }

    [Fact]
    public async Task Two_signals_at_once_hire_the_parked_role_only_once()
    {
        var key = await ParkArchitectAsync();
        _approval.Approved.Add(key);
        var (id, version) = (key.Split('@')[0], int.Parse(key.Split('@')[1], System.Globalization.CultureInfo.InvariantCulture));

        await Task.WhenAll(Completer().OnApprovedAsync(id, version, "o", default), Completer().OnApprovedAsync(id, version, "o", default), Step().ApplyAsync(Plan(), Plans.Context("h2"), default));

        Assert.Equal(1, _pool.Instantiated.Count(i => i == id));
    }

    [Fact]
    public async Task A_hire_that_is_still_refused_stays_parked()
    {
        var key = await ParkArchitectAsync();
        var (id, version) = (key.Split('@')[0], int.Parse(key.Split('@')[1], System.Globalization.CultureInfo.InvariantCulture));

        await Completer().OnApprovedAsync(id, version, "owner-1", default);

        Assert.Contains(key, _state.LoadPending());
        Assert.DoesNotContain(id, _pool.Instantiated);
    }

    [Fact]
    public void The_older_state_file_shape_is_still_read()
    {
        Directory.CreateDirectory(Path.Combine(_root, "setup"));
        File.WriteAllText(Path.Combine(_root, "setup", "team-roster.json"), "[\"reviewer@1\"]");

        Assert.Contains("reviewer@1", _state.Load());
        Assert.Empty(_state.LoadPending());
        _state.AddPending("architect@1");
        Assert.Contains("reviewer@1", _state.Load());
        Assert.Contains("architect@1", _state.LoadPending());
    }
}
