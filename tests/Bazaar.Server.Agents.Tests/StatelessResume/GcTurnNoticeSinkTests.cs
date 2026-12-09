using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.Agents.Tests.StatelessResume;

public sealed class GcTurnNoticeSinkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_notice_is_written_as_a_system_event_with_its_reason_and_one_id_per_turn_and_reason()
    {
        var writer = new CapturingWriter();
        var gc = Guid.CreateVersion7();
        var notice = new TurnNotice(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), gc.ToString("D"), TurnNoticeReasons.UnfinishedAtResume);

        await new GcTurnNoticeSink(writer).NoticeAsync(notice, Ct);

        var request = Assert.Single(writer.Requests);
        Assert.Equal(gc, request.GcId);
        Assert.Equal(GcEventKinds.System, request.Kind);
        Assert.Equal($"turn-notice:{notice.TurnId:N}:unfinished_at_resume", request.ClientMsgId);
        using var payload = JsonDocument.Parse(request.PayloadJson!);
        Assert.Equal("task.notice", payload.RootElement.GetProperty("kind").GetString());
        Assert.Equal("unfinished_at_resume", payload.RootElement.GetProperty("reason").GetString());
        Assert.Equal(notice.TurnId.ToString("D"), payload.RootElement.GetProperty("turn_id").GetString());
    }

    [Fact]
    public async Task A_notice_with_no_gc_is_dropped()
    {
        var writer = new CapturingWriter();

        await new GcTurnNoticeSink(writer).NoticeAsync(new TurnNotice(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, TurnNoticeReasons.UnfinishedAtResume), Ct);
        await new GcTurnNoticeSink(writer).NoticeAsync(new TurnNotice(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "not-a-guid", TurnNoticeReasons.UnfinishedAtResume), Ct);

        Assert.Empty(writer.Requests);
    }

    [Fact]
    public async Task A_notice_for_an_archived_gc_is_skipped()
    {
        var writer = new CapturingWriter { Throw = new GcArchivedException(Guid.NewGuid()) };

        await new GcTurnNoticeSink(writer).NoticeAsync(
            new TurnNotice(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid().ToString("D"), TurnNoticeReasons.UnfinishedAtResume), Ct);
    }

    private sealed class CapturingWriter : IGcLogWriter
    {
        public List<AppendRequest> Requests { get; } = [];

        public Exception? Throw { get; init; }

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            if (Throw is not null)
                throw Throw;
            Requests.Add(request);
            return Task.FromResult<AppendResult>(null!);
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
