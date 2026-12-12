using Bazaar.Server.Security.Audit;
using Cdax.Setup;

namespace Bazaar.Server.Setup.Team.Tests;

internal sealed class RecordingAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("audit down");
        }

        Entries.Add(e);
        return Task.CompletedTask;
    }
}

internal static class Plans
{
    public static SetupPlan With(params (string Key, string Json)[] settings)
    {
        var plan = new SetupPlan();
        foreach (var (key, json) in settings)
        {
            plan.Settings[key] = System.Text.Json.JsonElement.Parse(json);
        }

        return plan;
    }

    public static SetupApplyContext Context(string hash = "h1") =>
        new(hash, SetupEntryPath.Wizard, "operator", null, null, null!, []);
}

internal sealed class FakeOwner(Guid? id) : Bazaar.Server.Setup.FirstRun.IFirstRunOwner
{
    public Task<Guid?> GetOwnerPrincipalIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(id);
}

internal sealed class FakeRoutes(params string[] models) : Bazaar.Server.Setup.FirstRun.IDefaultAgentRoutes
{
    public Task<IReadOnlyList<string>> GetWhitelistAsync(IReadOnlyList<string> requestedSources, string profile, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>(models);
}

/// <summary>A pool where a test decides each template's standing; it counts proposals and instantiations.</summary>
internal sealed class FakePool : Bazaar.Server.TalentPool.ITalentPool
{
    private readonly Dictionary<string, Bazaar.Server.TalentPool.TalentTemplate> _templates = [];

    public static Guid AgentIdFor(string templateId) => new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(templateId)).AsSpan(0, 16));

    public Dictionary<string, Bazaar.Server.TalentPool.TemplateStanding> Standing { get; } = [];


    public IReadOnlyCollection<Bazaar.Server.TalentPool.TalentTemplate> Templates => _templates.Values;

    public Task<Bazaar.Server.TalentPool.TemplateSubmitResult> SubmitAsync(Bazaar.Server.TalentPool.SoulManifest manifest, string actorId, CancellationToken ct)
    {
        var id = Bazaar.Server.TalentPool.ManifestValidator.TemplateIdFor(manifest.Name);
        var duplicate = _templates.ContainsKey(id);
        var template = new Bazaar.Server.TalentPool.TalentTemplate(id, 1, manifest, Bazaar.Server.TalentPool.ManifestValidator.ContentSha(manifest), actorId, DateTimeOffset.UnixEpoch);
        _templates[id] = template;
        return Task.FromResult(new Bazaar.Server.TalentPool.TemplateSubmitResult(id, 1, template.ContentSha, duplicate));
    }

    public Task<Bazaar.Server.TalentPool.TalentTemplateView?> GetAsync(string templateId, int? version, CancellationToken ct) =>
        Task.FromResult(_templates.TryGetValue(templateId, out var t)
            ? new Bazaar.Server.TalentPool.TalentTemplateView(t, Standing.GetValueOrDefault(templateId, Bazaar.Server.TalentPool.TemplateStanding.Quarantined))
            : null);

    public Task<IReadOnlyList<Bazaar.Server.TalentPool.TalentTemplateView>> ListAsync(CancellationToken ct) => throw new NotSupportedException();

    public List<string> Instantiated { get; } = [];

    public int Proposals { get; private set; }

    public Task<Bazaar.Server.TalentPool.TemplateStanding> ProposeHireAsync(string templateId, int version, Guid gcId, string proposerId, DateTimeOffset deadline, CancellationToken ct)
    {
        Proposals++;
        return Task.FromResult(Bazaar.Server.TalentPool.TemplateStanding.VotePending);
    }

    public string? RefuseFor { get; set; }

    public FakeApproval? Approval { get; set; }

    public List<string> Released { get; } = [];

    public List<string> Owners { get; } = [];

    public Task<string> HireByOwnerAsync(string templateId, int version, string ownerId, CancellationToken ct)
    {
        if (templateId == RefuseFor)
        {
            throw new Bazaar.Server.TalentPool.InstantiationRefusedException("refused");
        }

        var template = _templates[templateId];
        Released.Add(template.HireKey);
        if (template.Manifest.ToolAllowlist.Count > 0 && Approval is not null && !Approval.Approved.Contains(template.HireKey))
        {
            throw new Bazaar.Server.TalentPool.InstantiationRefusedException("no Tier 2 approval");
        }

        Owners.Add(ownerId);
        Instantiated.Add(templateId);
        return Task.FromResult(AgentIdFor(templateId).ToString("D"));
    }

    public Task<string> InstantiateAsync(string templateId, int version, string actorId, CancellationToken ct) => throw new NotSupportedException();
}

/// <summary>The owner's device-signed approvals: a test adds a hire key to simulate the owner signing. Setup never adds one.</summary>
internal sealed class FakeApproval : Bazaar.Server.TalentPool.ITalentToolGrantApproval
{
    public HashSet<string> Approved { get; } = [];

    public Task<bool> IsApprovedAsync(string hireKey, IReadOnlyList<string> tools, CancellationToken ct) => Task.FromResult(Approved.Contains(hireKey));
}

internal sealed class FakeProjects : Bazaar.Server.Projects.IProjectStore
{
    public Guid ProjectId { get; } = Guid.NewGuid();

    public bool Created { get; private set; }

    public Task<Bazaar.Server.Projects.ProjectWriteResult> CreateAsync(Bazaar.Server.Projects.ProjectActor actor, string slug, string title, CancellationToken ct = default)
    {
        Created = true;
        return Task.FromResult(Bazaar.Server.Projects.ProjectWriteResult.Ok);
    }

    public Task<Bazaar.Server.Projects.ProjectRecord?> GetAsync(string slug, CancellationToken ct = default) =>
        Task.FromResult<Bazaar.Server.Projects.ProjectRecord?>(Created ? new(ProjectId, slug, "Company", Bazaar.Server.Projects.ProjectState.Active, "owner", DateTimeOffset.UnixEpoch, 1) : null);

    public Task<Bazaar.Server.Projects.ProjectWriteResult> AddMemberAsync(Bazaar.Server.Projects.ProjectActor actor, string slug, Bazaar.Server.Projects.ProjectPrincipalKind kind, Guid principalId, Bazaar.Server.Projects.ProjectRole role, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Bazaar.Server.Projects.ProjectWriteResult> EndMembershipAsync(Bazaar.Server.Projects.ProjectActor actor, string slug, Bazaar.Server.Projects.ProjectPrincipalKind kind, Guid principalId, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Bazaar.Server.Projects.ProjectWriteResult> ArchiveAsync(Bazaar.Server.Projects.ProjectActor actor, string slug, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Bazaar.Server.Projects.ProjectRecord?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<Bazaar.Server.Projects.ProjectMemberRecord>> ListMembersAsync(string slug, CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>An in-memory role column: a test seeds an existing role, and the writer sets a role only while none exists.</summary>
internal sealed class FakeRoleWriter : Bazaar.Server.Agents.Data.IAgentRoleWriter
{
    public Dictionary<Guid, string> Roles { get; } = [];

    public bool Throw { get; set; }

    public Task<bool> SetRoleIfUnsetAsync(Guid agentId, string role, CancellationToken ct = default)
    {
        if (Throw)
        {
            throw new InvalidOperationException("db down");
        }

        return Task.FromResult(Roles.TryAdd(agentId, role));
    }
}
