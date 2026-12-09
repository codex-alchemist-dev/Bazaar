using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Setup.FirstRun;

namespace Bazaar.Server.Interrupts.Agents.Tests;

internal sealed class FakeOwner : IFirstRunOwner
{
    public Task<Guid?> GetOwnerPrincipalIdAsync(CancellationToken cancellationToken = default) => Task.FromResult<Guid?>(Guid.Parse("aaaaaaaa-0000-7000-8000-000000000001"));
}

/// <summary>A reversible stand-in for the reason cipher.</summary>
internal sealed class PlainCipher : IInterruptReasonCipher
{
    public ValueTask<SealedReason> SealAsync(Guid authorId, string reason, CancellationToken ct = default) =>
        ValueTask.FromResult(new SealedReason(authorId, new byte[12], [.. Encoding.UTF8.GetBytes(reason), .. new byte[16]]));

    public ValueTask<string?> OpenAsync(SealedReason value, CancellationToken ct = default) =>
        ValueTask.FromResult<string?>(Encoding.UTF8.GetString(value.Ciphertext, 0, value.Ciphertext.Length - 16));
}

/// <summary>Records what the gate asks the runtime to resume.</summary>
internal sealed class FakeResumer : ITurnResumer
{
    public List<(Guid TurnId, TurnRunRequest Request)> Resumed { get; } = [];

    /// <summary>The reason the next resume reports.</summary>
    public TurnEndReason Result { get; set; } = TurnEndReason.FinalMessage;

    public Exception? Throw { get; set; }

    public Task<TurnRunOutcome> ResumeAsync(Guid turnId, TurnRunRequest request, CancellationToken cancellationToken)
    {
        if (Throw is { } failure)
            throw failure;
        Resumed.Add((turnId, request));
        return Task.FromResult(new TurnRunOutcome(turnId, Result, null, 1));
    }
}

/// <summary>Reports every turn as running unless told otherwise; only <see cref="GetAsync"/> is used by the gate.</summary>
internal sealed class FakeTurns : ITurnStore
{
    public TurnStatus Status { get; set; } = TurnStatus.Running;

    public Task<TurnRecord?> GetAsync(Guid turnId, CancellationToken ct = default) =>
        Task.FromResult<TurnRecord?>(new TurnRecord(turnId, Guid.Empty, Guid.Empty, TurnRole.Actor, null, 0, "mention", Status, DateTimeOffset.UnixEpoch, null, "{}"));

    public Task<Guid> StartAsync(TurnStart turn, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<bool> EndAsync(Guid turnId, TurnStatus status, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<bool> SetContextManifestAsync(Guid turnId, string manifestJson, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<TurnRecord>> ListRunningAsync(Guid agentId, CancellationToken ct = default) => throw new NotSupportedException();
}

internal sealed class CapturingGcWriter : IGcLogWriter
{
    public List<AppendRequest> Appended { get; } = [];

    public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
    {
        Appended.Add(request);
        return Task.FromResult(new AppendResult(request.GcId, Appended.Count, Guid.NewGuid(), false, DateTimeOffset.UnixEpoch));
    }

    public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class StubStack : IInterruptStackService
{
    public Task<InterruptFrame> PushAsync(Guid agentId, Guid authorId, InterruptSource source, string reason, Guid gcId, DateTimeOffset? ttlAt = null, bool emergency = false, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<InterruptFrame?> PopAsync(Guid agentId, Guid frameId, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<InterruptFrame>> GetStackAsync(Guid agentId, CancellationToken ct = default) => throw new NotSupportedException();
}

internal sealed class StubResumeStore : IInterruptResumeStore
{
    public Task<InterruptFrame?> FindUnclaimedActiveAsync(Guid agentId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> RecordSuspendedAsync(Guid frameId, Guid agentId, Guid turnId, string requestJson, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<SuspendedTurn>> ListDueAsync(Guid? agentId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> MarkResumedAsync(Guid frameId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>Like the real runner: a resumer that holds the gate it is resolved with.</summary>
internal sealed class GateHoldingResumer(ITurnInterruptGate? gate) : ITurnResumer
{
    public ITurnInterruptGate? Gate { get; } = gate;

    public Task<TurnRunOutcome> ResumeAsync(Guid turnId, TurnRunRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
}
