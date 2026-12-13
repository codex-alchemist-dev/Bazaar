namespace Bazaar.Client.MemoryInbox.Tests;

/// <summary>A scripted <see cref="IMemoryInboxPort"/>: items in memory, calls recorded, answers settable.</summary>
internal sealed class FakeInboxPort : IMemoryInboxPort
{
    public List<InboxItemInfo> Items { get; } = [];

    public Dictionary<Guid, (string Proposed, string? Current)> Texts { get; } = [];

    public List<string> Calls { get; } = [];

    public InboxCallStatus ListStatus { get; set; } = InboxCallStatus.Ok;

    public InboxCallStatus PromoteStatus { get; set; } = InboxCallStatus.Ok;

    public InboxCallStatus RejectStatus { get; set; } = InboxCallStatus.Ok;

    public EraseOutcome EraseAnswer { get; set; } = new(InboxCallStatus.Ok, 3, 1, 0, "0123456789abcdef", null);

    public EraseOrderInput? LastErase { get; private set; }

    public InboxItemInfo Add(string title, string path = "agents/a/memory/semantic/x.md", string op = "rewrite", string status = "pending", string text = "new text", string? current = "old text", bool tainted = false)
    {
        var item = new InboxItemInfo(Guid.NewGuid(), FakeAgent, op, "patch", path, title, status, tainted, "because", DateTimeOffset.UtcNow, null, null);
        Items.Add(item);
        Texts[item.Id] = (text, current);
        return item;
    }

    public const string FakeAgent = "22222222-2222-2222-2222-222222222222";

    public Task<InboxResult<IReadOnlyList<InboxItemInfo>>> ListAsync(string? agentId, string? status, int limit, CancellationToken cancellationToken)
    {
        Calls.Add($"list agent={agentId} status={status}");
        if (ListStatus != InboxCallStatus.Ok)
        {
            return Task.FromResult(new InboxResult<IReadOnlyList<InboxItemInfo>>(ListStatus));
        }

        IReadOnlyList<InboxItemInfo> found = [.. Items.Where(i => (status is null || i.Status == status) && (agentId is null || i.AgentId == agentId))];
        return Task.FromResult(new InboxResult<IReadOnlyList<InboxItemInfo>>(InboxCallStatus.Ok, found));
    }

    public Task<InboxResult<InboxItemDetail>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        Calls.Add("get " + id);
        var item = Items.FirstOrDefault(i => i.Id == id);
        return Task.FromResult(item is null
            ? new InboxResult<InboxItemDetail>(InboxCallStatus.NotFound)
            : new InboxResult<InboxItemDetail>(InboxCallStatus.Ok, new InboxItemDetail(item, Texts[id].Proposed, Texts[id].Current, "Proposed by the dreaming model, untrusted.")));
    }

    public Task<InboxCallStatus> PromoteAsync(Guid id, string tier, CancellationToken cancellationToken)
    {
        Calls.Add($"promote {tier}");
        Decide(id, PromoteStatus == InboxCallStatus.Ok ? "promoted" : PromoteStatus == InboxCallStatus.Stale ? "stale" : null);
        return Task.FromResult(PromoteStatus);
    }

    public Task<InboxCallStatus> RejectAsync(Guid id, string? reason, CancellationToken cancellationToken)
    {
        Calls.Add("reject " + reason);
        Decide(id, RejectStatus == InboxCallStatus.Ok ? "rejected" : null);
        return Task.FromResult(RejectStatus);
    }

    public Task<EraseOutcome> EraseAsync(EraseOrderInput order, CancellationToken cancellationToken)
    {
        Calls.Add("erase");
        LastErase = order;
        return Task.FromResult(EraseAnswer);
    }

    private void Decide(Guid id, string? status)
    {
        if (status is null)
        {
            return;
        }

        var at = Items.FindIndex(i => i.Id == id);
        if (at >= 0)
        {
            Items[at] = Items[at] with { Status = status };
        }
    }
}
