using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.RyuseiFuda.Board;
using Bazaar.Contracts.Kanban;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Core.Tests.Kanban.Phone;

/// <summary><see cref="WireKanbanBoardCommandClient"/> against a requester that answers like the server's owner board handlers (doc 12).</summary>
public sealed class WireKanbanBoardCommandClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid _project = Guid.CreateVersion7();
    private static readonly Guid _a = Guid.CreateVersion7();
    private static readonly Guid _b = Guid.CreateVersion7();

    private sealed class FakeRequester : IWireRequester
    {
        public List<(string Type, object Payload)> Sent { get; } = [];
        public object? Reply { get; set; }
        public Exception? Failure { get; set; }

        public Task<TResponse> RequestAsync<TRequest, TResponse>(string type, TRequest payload, CancellationToken cancellationToken = default)
        {
            Sent.Add((type, payload!));
            if (Failure is not null)
            {
                throw Failure;
            }

            return Task.FromResult((TResponse)Reply!);
        }
    }

    private static WireRequestException WireFailure(string code) => new(new WireError(code, "nope", null));

    [Fact]
    public async Task Create_sends_an_empty_id_for_a_new_board_and_returns_the_generated_one()
    {
        var requests = new FakeRequester { Reply = new KanbanBoardCreateReply(KanbanBoardCreateStatuses.Applied, _project) };

        var result = await new WireKanbanBoardCommandClient(requests).CreateBoardAsync("Launch", null, Ct);

        var sent = Assert.Single(requests.Sent);
        Assert.Equal(WireTypes.BoardCreate, sent.Type);
        Assert.Equal(new KanbanBoardCreateRequest(Guid.Empty, "Launch"), sent.Payload);
        Assert.Equal(new CreateBoardResult.Applied(_project), result);
    }

    [Fact]
    public async Task Create_with_an_id_sends_it_to_rename()
    {
        var requests = new FakeRequester { Reply = new KanbanBoardCreateReply(KanbanBoardCreateStatuses.Applied, _project) };

        await new WireKanbanBoardCommandClient(requests).CreateBoardAsync("Renamed", _project, Ct);

        Assert.Equal(new KanbanBoardCreateRequest(_project, "Renamed"), requests.Sent[0].Payload);
    }

    [Theory]
    [InlineData("invalid", false)]
    [InlineData("applied", true)]
    [InlineData("mystery", false)]
    public async Task Create_replies_the_client_cannot_use_are_invalid(string status, bool _)
    {
        // "applied" with no id is a broken server, so it is invalid too.
        var requests = new FakeRequester { Reply = new KanbanBoardCreateReply(status, null, "Name is blank.") };

        var result = await new WireKanbanBoardCommandClient(requests).CreateBoardAsync(" ", null, Ct);

        Assert.IsType<CreateBoardResult.Invalid>(result);
    }

    [Fact]
    public async Task Pin_sends_the_message_and_maps_every_status()
    {
        var gc = Guid.CreateVersion7();
        var message = Guid.CreateVersion7();
        var task = Guid.CreateVersion7();
        var requests = new FakeRequester { Reply = new KanbanCardCreateReply(KanbanCardCreateStatuses.Created, task) };
        var client = new WireKanbanBoardCommandClient(requests);

        var created = await client.PinCardAsync(_project, gc, message, "Ship it", Ct);

        Assert.Equal(WireTypes.BoardCardCreate, requests.Sent[0].Type);
        Assert.Equal(new KanbanCardCreateRequest(_project, gc, message, "Ship it"), requests.Sent[0].Payload);
        Assert.Equal(new PinCardResult.Created(task), created);

        requests.Reply = new KanbanCardCreateReply(KanbanCardCreateStatuses.Refused, null, "Not in this GC.");
        Assert.Equal(new PinCardResult.Refused("Not in this GC."), await client.PinCardAsync(_project, gc, message, "x", Ct));

        requests.Reply = new KanbanCardCreateReply(KanbanCardCreateStatuses.Invalid, null, "Blank title.");
        Assert.Equal(new PinCardResult.Invalid("Blank title."), await client.PinCardAsync(_project, gc, message, " ", Ct));

        requests.Reply = new KanbanCardCreateReply("mystery", null);
        Assert.IsType<PinCardResult.Invalid>(await client.PinCardAsync(_project, gc, message, "x", Ct));

        requests.Reply = new KanbanCardCreateReply(KanbanCardCreateStatuses.Created, null);
        Assert.IsType<PinCardResult.Invalid>(await client.PinCardAsync(_project, gc, message, "x", Ct));
    }

    [Fact]
    public async Task Add_and_remove_send_the_remove_flag()
    {
        var requests = new FakeRequester { Reply = new KanbanEdgeReply(KanbanEdgeStatuses.Added, []) };
        var client = new WireKanbanBoardCommandClient(requests);

        await client.AddEdgeAsync(_project, _a, _b, Ct);
        requests.Reply = new KanbanEdgeReply(KanbanEdgeStatuses.Removed, []);
        await client.RemoveEdgeAsync(_project, _a, _b, Ct);

        Assert.All(requests.Sent, s => Assert.Equal(WireTypes.BoardEdge, s.Type));
        Assert.Equal(new KanbanEdgeRequest(_project, _a, _b, Remove: false), requests.Sent[0].Payload);
        Assert.Equal(new KanbanEdgeRequest(_project, _a, _b, Remove: true), requests.Sent[1].Payload);
    }

    [Theory]
    [InlineData(KanbanEdgeStatuses.Added, typeof(EdgeResult.Added))]
    [InlineData(KanbanEdgeStatuses.Removed, typeof(EdgeResult.Removed))]
    [InlineData(KanbanEdgeStatuses.NotPresent, typeof(EdgeResult.NotPresent))]
    [InlineData(KanbanEdgeStatuses.NotFound, typeof(EdgeResult.NotFound))]
    [InlineData(KanbanEdgeStatuses.CrossProject, typeof(EdgeResult.CrossProject))]
    [InlineData(KanbanEdgeStatuses.SelfEdge, typeof(EdgeResult.SelfEdge))]
    [InlineData(KanbanEdgeStatuses.Duplicate, typeof(EdgeResult.Duplicate))]
    [InlineData(KanbanEdgeStatuses.Cycle, typeof(EdgeResult.Cycle))]
    [InlineData(KanbanEdgeStatuses.TooManyBlockers, typeof(EdgeResult.TooManyBlockers))]
    [InlineData(KanbanEdgeStatuses.Invalid, typeof(EdgeResult.Invalid))]
    [InlineData("mystery", typeof(EdgeResult.Invalid))]
    public async Task Every_edge_status_maps_to_its_result(string status, Type expected)
    {
        var requests = new FakeRequester { Reply = new KanbanEdgeReply(status, [_a, _b, _a]) };

        var result = await new WireKanbanBoardCommandClient(requests).AddEdgeAsync(_project, _a, _b, Ct);

        Assert.IsType(expected, result);
    }

    [Fact]
    public async Task A_cycle_reply_carries_the_path()
    {
        var requests = new FakeRequester { Reply = new KanbanEdgeReply(KanbanEdgeStatuses.Cycle, [_a, _b, _a]) };

        var result = await new WireKanbanBoardCommandClient(requests).AddEdgeAsync(_project, _a, _b, Ct);

        Assert.Equal([_a, _b, _a], Assert.IsType<EdgeResult.Cycle>(result).Path);
    }

    [Fact]
    public async Task A_bad_request_error_is_invalid_for_every_command()
    {
        var requests = new FakeRequester { Failure = WireFailure(WireErrorCodes.BadRequest) };
        var client = new WireKanbanBoardCommandClient(requests);

        Assert.Equal(new CreateBoardResult.Invalid("nope"), await client.CreateBoardAsync("x", null, Ct));
        Assert.Equal(new PinCardResult.Invalid("nope"), await client.PinCardAsync(_project, _a, _b, "x", Ct));
        Assert.Equal(new EdgeResult.Invalid("nope"), await client.AddEdgeAsync(_project, _a, _b, Ct));
    }

    [Fact]
    public async Task Any_other_wire_error_or_a_lost_connection_reaches_the_caller()
    {
        var denied = new WireKanbanBoardCommandClient(new FakeRequester { Failure = WireFailure(WireErrorCodes.NotFound) });
        var dropped = new WireKanbanBoardCommandClient(new FakeRequester { Failure = new HttpRequestException("connection dropped") });

        await Assert.ThrowsAsync<WireRequestException>(() => denied.AddEdgeAsync(_project, _a, _b, Ct));
        await Assert.ThrowsAsync<WireRequestException>(() => denied.CreateBoardAsync("x", null, Ct));
        await Assert.ThrowsAsync<HttpRequestException>(() => dropped.PinCardAsync(_project, _a, _b, "x", Ct));
    }
}
