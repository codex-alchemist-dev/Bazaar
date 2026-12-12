using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Create;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.WorkLife.Handover;

namespace Bazaar.Server.WorkLife.Handover.Tests;

internal sealed class FakeCards(params HandoverCard[] cards) : IHandoverCardSource
{
    public Task<IReadOnlyList<HandoverCard>> ListOpenAsync(Guid agentId, CancellationToken ct) => Task.FromResult<IReadOnlyList<HandoverCard>>(cards);
}

internal sealed class FakeWriter : IGcLogWriter
{
    public List<AppendRequest> Appended { get; } = [];

    public HashSet<Guid> MissingGcs { get; } = [];

    public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
    {
        if (MissingGcs.Contains(request.GcId))
        {
            throw new Bazaar.Server.Gc.GcNotFoundException(request.GcId);
        }

        Appended.Add(request);
        return Task.FromResult(new AppendResult(request.GcId, Appended.Count, Guid.NewGuid(), false, DateTimeOffset.UnixEpoch));
    }

    public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class FakeCodec : IGcBodyCodec
{
    public List<(Guid Author, string Text)> Sealed { get; } = [];

    public ValueTask<MessageBody> SealAsync(Guid authorId, string text, CancellationToken ct)
    {
        Sealed.Add((authorId, text));
        return ValueTask.FromResult(new MessageBody(System.Text.Encoding.UTF8.GetBytes(text), Guid.NewGuid()));
    }

    public ValueTask<string?> OpenAsync(ReadOnlyMemory<byte> ciphertext, Guid keyId, ReadOnlyMemory<byte> nonce, CancellationToken ct) =>
        ValueTask.FromResult<string?>(System.Text.Encoding.UTF8.GetString(ciphertext.Span));
}

internal sealed class FakeAgents(string name = "Charles") : IAgentStore
{
    public Task<Guid> CreateAsync(string name, Guid? soulVersionId = null, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken ct = default) => throw new NotSupportedException();

    public Task<AgentRecord?> GetAsync(Guid agentId, CancellationToken ct = default) =>
        Task.FromResult<AgentRecord?>(new AgentRecord(agentId, name, null, AgentState.Active, DateTimeOffset.UnixEpoch));

    public Task<bool> SetStateAsync(Guid agentId, AgentState fromState, AgentState toState, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<AgentListing?> GetListingAsync(Guid agentId, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<AgentListing>> ListActiveAgentsAsync(CancellationToken ct = default) => throw new NotSupportedException();
}

internal sealed class FakePoster : IHandoverPoster
{
    public Queue<HandoverPostOutcome> Outcomes { get; } = new();

    public bool Throw { get; set; }

    public List<WrapUpOutcome> WrapUps { get; } = [];

    public List<(string Kind, Guid Agent, Guid? Episode, DateTimeOffset At)> Calls { get; } = [];

    public Task<HandoverPostOutcome> PostNoteAsync(Guid agentId, Guid episode, DateTimeOffset at, WrapUpOutcome wrapUp, CancellationToken ct)
    {
        Calls.Add(("note", agentId, episode, at));
        WrapUps.Add(wrapUp);
        return Next();
    }

    public Task<HandoverPostOutcome> PostPlanAsync(Guid agentId, DateTimeOffset at, CancellationToken ct)
    {
        Calls.Add(("plan", agentId, null, at));
        return Next();
    }

    private Task<HandoverPostOutcome> Next() =>
        Throw ? throw new InvalidOperationException("boom") : Task.FromResult(Outcomes.Count > 0 ? Outcomes.Dequeue() : HandoverPostOutcome.Posted);
}

internal static class Cards
{
    public static readonly Guid Gc1 = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    public static readonly Guid Gc2 = Guid.Parse("00000000-0000-0000-0000-0000000000a2");

    public static HandoverCard Make(string title, TaskState state, Guid? gc = null, int ageMinutes = 0, params string[] blockers) =>
        new(Guid.NewGuid(), title, state, gc ?? Gc1, DateTimeOffset.UnixEpoch.AddMinutes(-ageMinutes), blockers);
}

internal sealed class FakeEnsurer : IGcEnsurer
{
    public List<GcCreateRequest> Requests { get; } = [];

    public Exception? Throws { get; set; }

    public Task<bool> EnsureAsync(GcCreateRequest request, CancellationToken ct = default)
    {
        if (Throws is not null)
        {
            throw Throws;
        }

        Requests.Add(request);
        return Task.FromResult(true);
    }
}

internal sealed class FakeOwner(Guid? id) : IFirstRunOwner
{
    public Task<Guid?> GetOwnerPrincipalIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(id);
}

internal sealed class FakeInbox : IInboxStore
{
    public List<InboxEnqueue> Enqueued { get; } = [];

    public List<InboxRow> Pending { get; } = [];

    public List<Guid> Completed { get; } = [];

    public Task<bool> EnqueueAsync(InboxEnqueue item, CancellationToken ct = default)
    {
        Enqueued.Add(item);
        Pending.Add(new InboxRow(Guid.NewGuid(), item.Kind, item.Priority, item.GcId, item.GcSeq, item.SourceRef));
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<InboxRow>> PeekDueAsync(Guid agentId, int limit, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<InboxRow>>([.. Pending]);

    public Task<IReadOnlyList<DueAgent>> PeekDueAgentsAsync(int limit, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<InboxRow>> ClaimAsync(Guid agentId, string holder, int limit, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> ClaimByIdAsync(Guid agentId, string holder, IReadOnlyCollection<Guid> ids, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Guid>>([.. ids.Where(id => Pending.Any(r => r.InboxItemId == id))]);

    public Task<int> CompleteAsync(string holder, IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        Completed.AddRange(ids);
        Pending.RemoveAll(r => ids.Contains(r.InboxItemId));
        return Task.FromResult(ids.Count);
    }

    public Task<int> ReleaseAsync(string holder, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<int> CountAsync(Guid agentId, InboxState state, CancellationToken ct = default) => Task.FromResult(state == InboxState.Pending ? Pending.Count : 0);
}

internal sealed class FakeClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}
