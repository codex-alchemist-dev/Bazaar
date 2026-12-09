namespace Bazaar.Server.Vms.Kvm.Tests;

/// <summary>An in-memory <see cref="IKvmHost"/>. Records every call and keeps each domain's state.</summary>
internal sealed class FakeKvmHost : IKvmHost
{
    private readonly Dictionary<string, KvmDomainState> _domains = new(StringComparer.Ordinal);

    public List<string> Calls { get; } = [];

    public KvmDomainDefinition? Defined { get; private set; }

    public string? ParentDisk { get; private set; }

    public Exception? FailDefine { get; set; }

    public void Set(string name, KvmDomainState state) => _domains[name] = state;

    public Task<string> CreateBackedDiskAsync(string domainName, string parentDiskPath, CancellationToken ct)
    {
        Calls.Add($"disk:{domainName}");
        ParentDisk = parentDiskPath;
        return Task.FromResult($"vms/{domainName}/disk.qcow2");
    }

    public Task DefineAsync(KvmDomainDefinition domain, CancellationToken ct)
    {
        Calls.Add($"define:{domain.Name}");
        if (FailDefine is not null)
        {
            throw FailDefine;
        }

        Defined = domain;
        _domains[domain.Name] = KvmDomainState.Off;
        if (domain.Bridge is not null)
            DomainBridges[domain.Name] = domain.Bridge;
        return Task.CompletedTask;
    }

    public Task StartAsync(string domainName, CancellationToken ct) => Move("start", domainName, KvmDomainState.Running);

    public Task StopAsync(string domainName, bool force, CancellationToken ct) => Move(force ? "stop-force" : "stop", domainName, KvmDomainState.Off);

    public Task SaveAsync(string domainName, CancellationToken ct) => Move("save", domainName, KvmDomainState.Saved);

    public Task CheckpointAsync(string domainName, string checkpointName, CancellationToken ct)
    {
        Calls.Add($"checkpoint:{domainName}:{checkpointName}");
        return Task.CompletedTask;
    }

    public Task RestoreAsync(string domainName, string checkpointName, CancellationToken ct)
    {
        Calls.Add($"restore:{domainName}:{checkpointName}");
        return Task.CompletedTask;
    }

    public List<string> DeletedParents { get; } = [];

    public Task DeleteParentDiskAsync(string parentDiskPath, CancellationToken ct)
    {
        Calls.Add($"delete-parent:{parentDiskPath}");
        DeletedParents.Add(parentDiskPath);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string domainName, bool deleteDisk, CancellationToken ct)
    {
        Calls.Add($"remove:{domainName}:{deleteDisk}");
        _domains.Remove(domainName);
        DomainBridges.Remove(domainName);
        return Task.CompletedTask;
    }

    public Task<KvmDomainState> GetStateAsync(string domainName, CancellationToken ct) =>
        Task.FromResult(_domains.TryGetValue(domainName, out var state) ? state : KvmDomainState.Missing);

    /// <summary>The CID <see cref="GetVsockCidAsync"/> answers with. Null by default, like a domain that is not running.</summary>
    public uint? VsockCid { get; set; }

    /// <summary>Bridges that exist on the fake host, and the bridge each domain's NIC was defined on.</summary>
    public HashSet<string> Bridges { get; } = [];

    public Dictionary<string, string> DomainBridges { get; } = new(StringComparer.Ordinal);

    /// <summary>Set to make the next bridge creation fail.</summary>
    public Exception? FailEnsureBridge { get; set; }

    public Task EnsureBridgeAsync(string bridgeName, CancellationToken ct)
    {
        Calls.Add($"ensure-bridge:{bridgeName}");
        if (FailEnsureBridge is { } failure)
            throw failure;
        Bridges.Add(bridgeName);
        return Task.CompletedTask;
    }

    public Task<string?> GetBridgeAsync(string domainName, CancellationToken ct) =>
        Task.FromResult(DomainBridges.TryGetValue(domainName, out var bridge) ? bridge : null);

    public Task<bool> RemoveBridgeIfUnusedAsync(string bridgeName, CancellationToken ct)
    {
        Calls.Add($"remove-bridge:{bridgeName}");
        if (DomainBridges.ContainsValue(bridgeName))
            return Task.FromResult(false);
        Bridges.Remove(bridgeName);
        return Task.FromResult(true);
    }

    public Task<uint?> GetVsockCidAsync(string domainName, CancellationToken ct)
    {
        Calls.Add($"cid:{domainName}");
        return Task.FromResult(VsockCid);
    }

    private Task Move(string call, string domainName, KvmDomainState next)
    {
        Calls.Add($"{call}:{domainName}");
        _domains[domainName] = next;
        return Task.CompletedTask;
    }
}

internal sealed class FixedParentResolver(string directory) : IKvmParentResolver
{
    public string ResolveParentDisk(Bazaar.Server.Vms.Lifecycle.ImageVersionId parent) => Path.Combine(directory, parent.Value.ToString("N") + ".qcow2");
}

internal sealed class FixedHostFacts(Bazaar.Contracts.Modules.HostFacts facts) : Bazaar.Contracts.Modules.IHostFactsSource
{
    public Bazaar.Contracts.Modules.HostFacts Current() => facts;

    public static Bazaar.Contracts.Modules.HostFacts LinuxWithKvm() =>
        new("linux", "x64", new HashSet<string>(["kvm"], StringComparer.Ordinal));
}
