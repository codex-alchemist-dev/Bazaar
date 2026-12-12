using System.Security.Cryptography;
using System.Text;
using Bazaar.Approvals;
using Bazaar.Skills;

namespace Bazaar.Client.Skills.Tests;

/// <summary>An in-test Skills server: versions, Vault files, grants, and the calls it received.</summary>
internal sealed class FakeSkillsPort : ISkillsPort
{
    public List<SkillVersionInfo> Versions { get; } = [];

    public Dictionary<string, Dictionary<string, string>> Folders { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, HashSet<string>> Grants { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Calls { get; } = [];

    public SkillsCallStatus? ListStatus { get; set; }

    public SkillsCallStatus? ActionStatus { get; set; }

    public Func<SkillFilesView, SkillFilesView>? TamperFiles { get; set; }

    public (OwnerPayload Payload, byte[] Signature)? Approval { get; private set; }

    public string AddFolder(string name, string text)
    {
        Folders[name] = new Dictionary<string, string>(StringComparer.Ordinal) { ["SKILL.md"] = text };
        return Digest(name);
    }

    public string Digest(string name) => SkillDigest.Compute(Folders[name].Select(f => new SkillFile(f.Key, Encoding.UTF8.GetBytes(f.Value))));

    public Task<SkillsResult<IReadOnlyList<SkillVersionInfo>>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult(ListStatus is { } s ? new SkillsResult<IReadOnlyList<SkillVersionInfo>>(s) : new(SkillsCallStatus.Ok, [.. Versions]));

    public Task<SkillsResult<IReadOnlyList<string>>> ListFoldersAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new SkillsResult<IReadOnlyList<string>>(SkillsCallStatus.Ok, [.. Folders.Keys.Order(StringComparer.Ordinal)]));

    public Task<SkillsResult<SkillFilesView>> GetFilesAsync(string name, string digest, CancellationToken cancellationToken)
    {
        Calls.Add($"files {name}");
        if (!Folders.TryGetValue(name, out var files))
        {
            return Task.FromResult(new SkillsResult<SkillFilesView>(SkillsCallStatus.NotFound));
        }

        if (Digest(name) != digest)
        {
            return Task.FromResult(new SkillsResult<SkillFilesView>(SkillsCallStatus.TextChanged));
        }

        var view = new SkillFilesView(name, digest, "external", [.. files.Select(f => new SkillFileView(f.Key, f.Value.Length, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(f.Value))), f.Value))]);
        return Task.FromResult(new SkillsResult<SkillFilesView>(SkillsCallStatus.Ok, TamperFiles?.Invoke(view) ?? view));
    }

    public Task<SkillsResult<string>> RegisterAsync(string name, string source, CancellationToken cancellationToken)
    {
        Calls.Add($"register {name} {source}");
        if (!Folders.ContainsKey(name))
        {
            return Task.FromResult(new SkillsResult<string>(SkillsCallStatus.NotFound));
        }

        var digest = Digest(name);
        Versions.Insert(0, new SkillVersionInfo(name, digest, SkillVersionState.Quarantined, source, "desc", 10, null));
        return Task.FromResult(new SkillsResult<string>(SkillsCallStatus.Ok, digest));
    }

    public Task<SkillsCallStatus> ReviewAsync(string name, string digest, CancellationToken cancellationToken) =>
        Move(name, digest, "review", SkillVersionState.Quarantined, SkillVersionState.Reviewed);

    public Task<SkillsCallStatus> ApproveAsync(string name, string digest, OwnerPayload payload, byte[] signature, CancellationToken cancellationToken)
    {
        Approval = (payload, signature);
        return Move(name, digest, "approve", SkillVersionState.Reviewed, SkillVersionState.Approved);
    }

    public Task<SkillsCallStatus> RevokeAsync(string name, string digest, CancellationToken cancellationToken)
    {
        var v = Versions.FirstOrDefault(x => x.Name == name && x.Digest == digest);
        return Move(name, digest, "revoke", v?.State ?? SkillVersionState.Quarantined, SkillVersionState.Revoked);
    }

    public Task<SkillsResult<IReadOnlyList<string>>> ListAgentGrantsAsync(string agentId, CancellationToken cancellationToken) =>
        Task.FromResult(new SkillsResult<IReadOnlyList<string>>(SkillsCallStatus.Ok, Grants.TryGetValue(agentId, out var g) ? [.. g] : []));

    public Task<SkillsCallStatus> SetGrantAsync(string name, string agentId, bool granted, CancellationToken cancellationToken)
    {
        Calls.Add($"{(granted ? "grant" : "ungrant")} {name} {agentId}");
        if (!Grants.TryGetValue(agentId, out var set))
        {
            Grants[agentId] = set = new HashSet<string>(StringComparer.Ordinal);
        }

        _ = granted ? set.Add(name) : set.Remove(name);
        return Task.FromResult(SkillsCallStatus.Ok);
    }

    private Task<SkillsCallStatus> Move(string name, string digest, string call, SkillVersionState from, SkillVersionState to)
    {
        Calls.Add($"{call} {name}");
        if (ActionStatus is { } forced)
        {
            return Task.FromResult(forced);
        }

        var i = Versions.FindIndex(v => v.Name == name && v.Digest == digest);
        if (i < 0)
        {
            return Task.FromResult(SkillsCallStatus.NotFound);
        }

        if (Versions[i].State != from)
        {
            return Task.FromResult(SkillsCallStatus.WrongState);
        }

        Versions[i] = Versions[i] with { State = to, ApprovedBy = to == SkillVersionState.Approved ? "owner" : Versions[i].ApprovedBy };
        return Task.FromResult(SkillsCallStatus.Ok);
    }
}
