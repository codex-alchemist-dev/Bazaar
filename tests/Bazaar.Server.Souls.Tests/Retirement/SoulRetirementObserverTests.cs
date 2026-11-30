using Bazaar.Contracts.Soul;
using Bazaar.Server.Souls.Retirement;
using Bazaar.Souls.Abstractions;

namespace Bazaar.Server.Souls.Tests.Retirement;

/// <summary>The agent retirement hook: runs the coordinator for a bound agent, does nothing otherwise, and is repeat-safe.</summary>
public sealed class SoulRetirementObserverTests
{
    private static readonly Guid _agentId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid _soulId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Bindings that the admin side retires; a retired agent resolves to no Soul, as in the real binding table.</summary>
    private sealed class InMemorySoulBindings : ISoulBindings, ISoulBindingAdmin
    {
        public Dictionary<Guid, Guid> Active { get; } = [];

        public List<Guid> RetiredAgents { get; } = [];

        public ValueTask<SoulRef?> ResolveAsync(Guid agentId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Active.TryGetValue(agentId, out var soulId) ? new SoulRef?(new SoulRef(soulId, 1)) : null);

        public ValueTask<bool> IsValidStampAsync(Guid agentId, SoulRef soul, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task BindAsync(Guid agentId, Guid soulId, string reason, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task RetireAsync(Guid agentId, string reason, CancellationToken cancellationToken)
        {
            RetiredAgents.Add(agentId);
            Active.Remove(agentId);
            return Task.CompletedTask;
        }
    }

    /// <summary>Records every subject it is asked to revoke for.</summary>
    private sealed class RecordingPassportRevoker : IPassportRevoker
    {
        public List<SoulRetirementSubject> Subjects { get; } = [];

        public Task<RetirementStepStatus> RevokeAsync(SoulRetirementSubject subject, CancellationToken cancellationToken)
        {
            Subjects.Add(subject);
            return Task.FromResult(RetirementStepStatus.Done);
        }
    }

    /// <summary>Records every subject it is asked to revoke for.</summary>
    private sealed class RecordingTokenRevoker : ITokenRevoker
    {
        public List<SoulRetirementSubject> Subjects { get; } = [];

        public Task<RetirementStepStatus> RevokeAsync(SoulRetirementSubject subject, CancellationToken cancellationToken)
        {
            Subjects.Add(subject);
            return Task.FromResult(RetirementStepStatus.Done);
        }
    }

    /// <summary>The observer requests no VM disk steps, so any call here is a bug.</summary>
    private sealed class UnusedDiskRetirer : IVmDiskRetirer
    {
        public Task<RetirementStepStatus> StopAsync(VmChildDisk disk, CancellationToken cancellationToken) => throw new InvalidOperationException("No disk step expected.");

        public Task<RetirementStepStatus> DeleteChildDiskAsync(VmChildDisk disk, CancellationToken cancellationToken) => throw new InvalidOperationException("No disk step expected.");

        public Task<RetirementStepStatus> DeleteParentDiskAsync(VmParentDisk disk, CancellationToken cancellationToken) => throw new InvalidOperationException("No disk step expected.");
    }

    private sealed class Rig
    {
        public Rig()
        {
            Bindings = new InMemorySoulBindings();
            Passports = new RecordingPassportRevoker();
            Tokens = new RecordingTokenRevoker();
            Ledger = new InMemoryRetirementLedger();
            var coordinator = new RetirementCoordinator(Passports, Tokens, new UnusedDiskRetirer(), Ledger, TimeProvider.System, Bindings);
            Observer = new SoulRetirementObserver(Bindings, coordinator);
        }

        public InMemorySoulBindings Bindings { get; }

        public RecordingPassportRevoker Passports { get; }

        public RecordingTokenRevoker Tokens { get; }

        public InMemoryRetirementLedger Ledger { get; }

        public SoulRetirementObserver Observer { get; }
    }

    [Fact]
    public async Task Bound_agent_is_retired_with_passport_and_token_revocation_and_its_binding_ended()
    {
        var rig = new Rig();
        rig.Bindings.Active[_agentId] = _soulId;

        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        var expected = new SoulRetirementSubject(_soulId, _agentId);
        Assert.Equal(expected, Assert.Single(rig.Passports.Subjects));
        Assert.Equal(expected, Assert.Single(rig.Tokens.Subjects));
        Assert.Equal(_agentId, Assert.Single(rig.Bindings.RetiredAgents));
        Assert.Empty(rig.Bindings.Active);

        var ledger = await rig.Ledger.ReadAsync(expected, TestContext.Current.CancellationToken);
        Assert.Contains(ledger, r => r.Step == RetirementStepKind.PassportRevocation && r.Status == RetirementStepStatus.Done);
        Assert.Contains(ledger, r => r.Step == RetirementStepKind.TokenRevocation && r.Status == RetirementStepStatus.Done);
    }

    [Fact]
    public async Task Agent_without_a_binding_triggers_no_revocation_and_no_binding_change()
    {
        var rig = new Rig();

        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        Assert.Empty(rig.Passports.Subjects);
        Assert.Empty(rig.Tokens.Subjects);
        Assert.Empty(rig.Bindings.RetiredAgents);
        Assert.Empty(await rig.Ledger.ReadAsync(new SoulRetirementSubject(_soulId, _agentId), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Second_retirement_of_the_same_agent_is_a_no_op()
    {
        var rig = new Rig();
        rig.Bindings.Active[_agentId] = _soulId;
        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        await rig.Observer.AgentRetiredAsync(_agentId, TestContext.Current.CancellationToken);

        Assert.Single(rig.Passports.Subjects);
        Assert.Single(rig.Tokens.Subjects);
        Assert.Single(rig.Bindings.RetiredAgents);
    }
}
