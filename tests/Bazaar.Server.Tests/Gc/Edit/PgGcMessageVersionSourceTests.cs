using System.Text;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Edit;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Write;

namespace Bazaar.Server.Tests.Gc.Edit;

/// <summary>The Postgres version source behind the history route returns every stored version, text opened, and feeds <see cref="MessageHistoryReader"/>.</summary>
public sealed class PgGcMessageVersionSourceTests(GcDb db) : IClassFixture<GcDb>
{
    private static readonly Guid _author = Guid.CreateVersion7();

    private static MessageBody Body(string text) => new(Encoding.UTF8.GetBytes(text), PlaintextGcBodyCodec.PlaintextKeyId);

    [Fact]
    public async Task Every_edit_version_is_returned_with_its_text_editor_and_seq()
    {
        GcTestSkip.WithoutDatabase();
        var ct = TestContext.Current.CancellationToken;
        var gc = await db.CreateGcAsync();
        var writer = new GcLogWriter(db.DataSource, new RecordingNotifier());
        await writer.AppendAsync(new AppendRequest(gc, GcEventKinds.Message, AuthorKind.Human, _author, SourceTrust.MemberHuman, "m-1") { Message = Body("first") }, ct);
        var messageId = await db.ScalarAsync<Guid>("SELECT message_id FROM gc_message WHERE gc_id = $1", gc);
        await writer.AppendAsync(new AppendRequest(gc, GcEventKinds.MessageEdit, AuthorKind.Human, _author, SourceTrust.MemberHuman, "e-1")
        {
            MessageId = messageId,
            Version = 2,
            Message = Body("second"),
        }, ct);

        var versions = await new PgGcMessageVersionSource(db.DataSource, new PlaintextGcBodyCodec()).ListVersionsAsync(gc, messageId, ct);

        Assert.Equal(["first", "second"], versions.OrderBy(v => v.Version).Select(v => v.Body).ToArray());
        Assert.All(versions, v => Assert.Equal(_author, v.EditorId));
        var found = Assert.IsType<MessageHistoryFound>(MessageHistoryReader.GetHistory(versions, new GcViewer(_author, PrincipalKind.Human), _ => true));
        Assert.True(found.History.Edited);
        Assert.True(found.History.Versions[0].Seq < found.History.Versions[1].Seq);
    }

    [Fact]
    public async Task An_unknown_message_or_gc_gives_an_empty_list()
    {
        GcTestSkip.WithoutDatabase();
        var source = new PgGcMessageVersionSource(db.DataSource, new PlaintextGcBodyCodec());

        Assert.Empty(await source.ListVersionsAsync(Guid.NewGuid(), Guid.NewGuid(), TestContext.Current.CancellationToken));
    }
}
