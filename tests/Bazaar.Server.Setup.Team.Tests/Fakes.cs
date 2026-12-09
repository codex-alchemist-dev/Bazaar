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

internal sealed class FakeGc(Guid? id) : Bazaar.Server.Setup.FirstRun.IGeneralGcReader
{
    public Task<Guid?> GetGeneralGcIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(id);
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

    public Dictionary<string, Bazaar.Server.TalentPool.TemplateStanding> Standing { get; } = [];

    public int Proposals { get; private set; }

    public List<string> Instantiated { get; } = [];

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

    public Task<Bazaar.Server.TalentPool.TemplateStanding> ProposeHireAsync(string templateId, int version, Guid gcId, string proposerId, DateTimeOffset deadline, CancellationToken ct)
    {
        Proposals++;
        Standing[templateId] = Bazaar.Server.TalentPool.TemplateStanding.VotePending;
        return Task.FromResult(Bazaar.Server.TalentPool.TemplateStanding.VotePending);
    }

    public Task<string> InstantiateAsync(string templateId, int version, string actorId, CancellationToken ct)
    {
        Instantiated.Add(templateId);
        return Task.FromResult("agent-" + templateId);
    }
}
