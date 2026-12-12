namespace Bazaar.Skills;

/// <summary>
/// A store in memory. The default when the host has no Postgres provider (state then lasts only until restart, so approvals do not survive it,
/// which fails closed), and the stand-in for unit tests.
/// </summary>
public sealed class InMemorySkillStore(TimeProvider? time = null) : ISkillStore
{
    private readonly object _gate = new();
    private readonly List<SkillVersion> _versions = [];
    private readonly List<SkillAuditEntry> _audit = [];
    private readonly HashSet<(Guid Agent, string Name)> _grants = [];
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public Task<bool> AddVersionAsync(SkillVersion version, string actor, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_versions.Any(v => v.Name == version.Name && v.Digest == version.Digest))
            {
                return Task.FromResult(false);
            }

            for (var i = 0; i < _versions.Count; i++)
            {
                var v = _versions[i];
                if (v.Name == version.Name && v.State is SkillState.Approved or SkillState.Reviewed)
                {
                    _versions[i] = v with { State = SkillState.Revoked };
                    _audit.Add(new SkillAuditEntry(v.Name, v.Digest, SkillAuditActions.Supersede, actor, _time.GetUtcNow()));
                }
            }

            _versions.Add(version with { State = SkillState.Quarantined });
            _audit.Add(new SkillAuditEntry(version.Name, version.Digest, SkillAuditActions.Register, actor, _time.GetUtcNow()));
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<SkillVersion?> FindAsync(string name, string digest, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_versions.FirstOrDefault(v => v.Name == name && v.Digest == digest));
        }
    }

    /// <inheritdoc />
    public Task<SkillVersion?> FindApprovedAsync(string name, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_versions.FirstOrDefault(v => v.Name == name && v.State == SkillState.Approved));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SkillVersion>> ListAsync(string? name, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IReadOnlyList<SkillVersion> list = [.. _versions.Where(v => name is null || v.Name == name).OrderByDescending(v => v.CreatedAt)];
            return Task.FromResult(list);
        }
    }

    /// <inheritdoc />
    public Task<bool> TransitionAsync(
        string name, string digest, IReadOnlyCollection<SkillState> allowedFrom, SkillState target, string actor, string? approvedSignatureRef, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var i = _versions.FindIndex(v => v.Name == name && v.Digest == digest);
            if (i < 0 || !allowedFrom.Contains(_versions[i].State))
            {
                return Task.FromResult(false);
            }

            if (target == SkillState.Approved)
            {
                for (var j = 0; j < _versions.Count; j++)
                {
                    if (j != i && _versions[j].Name == name && _versions[j].State == SkillState.Approved)
                    {
                        _versions[j] = _versions[j] with { State = SkillState.Revoked };
                    }
                }
            }

            _versions[i] = target == SkillState.Approved
                ? _versions[i] with { State = target, ApprovedBy = actor, ApprovedSignatureRef = approvedSignatureRef }
                : _versions[i] with { State = target };
            _audit.Add(new SkillAuditEntry(name, digest, ActionFor(target), actor, _time.GetUtcNow()));
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task AppendAuditAsync(SkillAuditEntry entry, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _audit.Add(entry);
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SkillAuditEntry>> ListAuditAsync(string name, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IReadOnlyList<SkillAuditEntry> list = [.. _audit.Where(a => a.Name == name)];
            return Task.FromResult(list);
        }
    }

    /// <inheritdoc />
    public Task GrantAsync(Guid agentId, string name, string actor, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_grants.Add((agentId, name)))
            {
                _audit.Add(new SkillAuditEntry(name, string.Empty, SkillAuditActions.Grant, actor + " agent:" + agentId.ToString("D"), _time.GetUtcNow()));
            }

            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task UngrantAsync(Guid agentId, string name, string actor, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_grants.Remove((agentId, name)))
            {
                _audit.Add(new SkillAuditEntry(name, string.Empty, SkillAuditActions.Ungrant, actor + " agent:" + agentId.ToString("D"), _time.GetUtcNow()));
            }

            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListGrantsAsync(Guid agentId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IReadOnlyList<string> list = [.. _grants.Where(g => g.Agent == agentId).Select(g => g.Name)];
            return Task.FromResult(list);
        }
    }

    private static string ActionFor(SkillState target) => target switch
    {
        SkillState.Reviewed => SkillAuditActions.Review,
        SkillState.Approved => SkillAuditActions.Approve,
        _ => SkillAuditActions.Revoke,
    };
}
