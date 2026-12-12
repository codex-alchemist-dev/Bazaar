using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;

using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Cdax.Testing;

namespace Bazaar.Client.Chat.Tests;

public class ChatViewModelTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");
    private static readonly Guid _author = Guid.Parse("0196a6f0-0000-7000-8000-000000000002");

    private static (FakeWireTransport Transport, GcChatSession Session, ChatTimeline Timeline) NewSession()
    {
        var transport = new FakeWireTransport();
        var timeline = new ChatTimeline(new Dictionary<Guid, ChatMember>(), "me", TimeZoneInfo.Utc);
        var client = new WireClient(transport, transport.Codec, new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "linux-test", DeviceClass = "linux", ClientBuild = "test", Jitter = () => 1.0 },
            new FakeClock());
        var session = new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "me"), timeline);
        return (transport, session, timeline);
    }

    /// <summary>Starts the session and waits until the subscribe frame has gone out, so sends reach the fake server.</summary>
    private static async Task<FakeConnection> ConnectAsync(FakeWireTransport transport, GcChatSession session)
    {
        await session.StartAsync(TestContext.Current.CancellationToken);
        while (transport.Count == 0 || !transport.Latest.SentOfType(WireTypes.Subscribe).Any())
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        return transport.Latest;
    }

    private static async Task<Envelope> AwaitRequestAsync(FakeConnection connection, string type)
    {
        while (!connection.SentOfType(type).Any())
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        return connection.SentOfType(type).Single();
    }

    [Fact]
    public void Refresh_copies_the_timeline_into_lines_and_status()
    {
        var (_, session, timeline) = NewSession();
        timeline.Apply(new WireGcMessage(_gc, 1, 1, Guid.NewGuid(), _author, "hi", DateTimeOffset.UnixEpoch, false, [], null));

        using var vm = new ChatViewModel(session);

        Assert.Single(vm.Lines);
        Assert.Equal("hi", vm.Lines[0].Text);
        Assert.Equal("connecting", vm.Status);
    }

    [Fact]
    public async Task A_successful_send_is_dispatched_back_to_the_ui_thread()
    {
        var (transport, session, _) = NewSession();
        var dispatched = new List<Action>();
        using var vm = new ChatViewModel(session, dispatched.Add);
        var connection = await ConnectAsync(transport, session);

        vm.Draft = "ping";
        var sending = vm.SendDraftAsync(TestContext.Current.CancellationToken);
        var request = await AwaitRequestAsync(connection, WireTypes.GcSend);
        connection.Push(new Envelope(1, WireTypes.GcSend, EnvelopeKind.Response, null, request.Id, null, null,
            DateTimeOffset.UnixEpoch, transport.Codec.EncodePayload(new GcSendResult(3, 1))));
        await sending;

        Assert.NotEmpty(dispatched);
        Assert.Equal(string.Empty, vm.Draft);
        Assert.Null(vm.Error);
    }

    [Fact]
    public async Task Sending_an_empty_draft_does_nothing()
    {
        var (transport, session, _) = NewSession();
        using var vm = new ChatViewModel(session);
        vm.Draft = "   ";

        await vm.SendDraftAsync(TestContext.Current.CancellationToken);

        Assert.Equal("   ", vm.Draft);
        Assert.Equal(0, transport.Count);
    }

    [Fact]
    public async Task A_refused_send_keeps_the_draft_and_shows_the_error()
    {
        var (transport, session, _) = NewSession();
        using var vm = new ChatViewModel(session);
        var connection = await ConnectAsync(transport, session);

        vm.Draft = "  hello  ";
        var sending = vm.SendDraftAsync(TestContext.Current.CancellationToken);
        var request = await AwaitRequestAsync(connection, WireTypes.GcSend);
        connection.Push(new Envelope(1, WireTypes.GcSend, EnvelopeKind.Error, null, request.Id, null, null,
            DateTimeOffset.UnixEpoch, transport.Codec.EncodePayload(new WireError("gc.forbidden", "no access", null))));
        await sending;

        Assert.Equal("hello", vm.Draft);
        Assert.Equal("Send failed: gc.forbidden", vm.Error);
    }

    [Fact]
    public async Task A_send_carries_the_waiting_attachments_and_clears_them()
    {
        var (transport, session, _) = NewSession();
        using var vm = new ChatViewModel(session);
        var connection = await ConnectAsync(transport, session);
        var card = new ChatAttachment("task", "6f0c1e7a-1111-4a5b-9c3d-000000000001") { Label = "Fix login" };

        Assert.True(vm.Attach(card));
        Assert.False(vm.Attach(card with { }));
        Assert.True(vm.HasPendingAttachments);
        vm.Draft = "please look";
        var sending = vm.SendDraftAsync(TestContext.Current.CancellationToken);
        var request = await AwaitRequestAsync(connection, WireTypes.GcSend);
        var sent = transport.Codec.DecodePayload<GcSend>(request);
        connection.Push(new Envelope(1, WireTypes.GcSend, EnvelopeKind.Response, null, request.Id, null, null,
            DateTimeOffset.UnixEpoch, transport.Codec.EncodePayload(new GcSendResult(3, 3))));
        await sending;

        Assert.Equal("please look", sent.Text);
        var reference = Assert.Single(sent.Refs!);
        Assert.Equal(("task", card.Id), (reference.Kind, reference.Id));
        Assert.Empty(vm.PendingAttachments);
        Assert.False(vm.HasPendingAttachments);
    }

    [Fact]
    public async Task Attachments_without_text_send_a_line_that_names_them_and_a_refusal_keeps_them()
    {
        var (transport, session, _) = NewSession();
        using var vm = new ChatViewModel(session);
        var connection = await ConnectAsync(transport, session);
        var file = new ChatAttachment("blob", "ab12") { Label = "notes.txt", MediaType = "text/plain" };
        vm.Attach(file);

        var sending = vm.SendDraftAsync(TestContext.Current.CancellationToken);
        var request = await AwaitRequestAsync(connection, WireTypes.GcSend);
        var sent = transport.Codec.DecodePayload<GcSend>(request);
        connection.Push(new Envelope(1, WireTypes.GcSend, EnvelopeKind.Error, null, request.Id, null, null,
            DateTimeOffset.UnixEpoch, transport.Codec.EncodePayload(new WireError(WireErrorCodes.BadRequest, "An attachment could not be found.", null))));
        await sending;

        Assert.Equal("Attached: file notes.txt", sent.Text);
        Assert.Equal("text/plain", Assert.Single(sent.Refs!).MediaType);
        Assert.Equal(string.Empty, vm.Draft);
        Assert.Equal(file, Assert.Single(vm.PendingAttachments));
        Assert.Equal("Send failed: bad_request (An attachment could not be found.)", vm.Error);
    }

    [Fact]
    public async Task A_send_waits_for_a_running_upload_and_takes_its_file()
    {
        var (transport, session, _) = NewSession();
        using var vm = new ChatViewModel(session);
        var connection = await ConnectAsync(transport, session);
        var upload = new TaskCompletionSource<ChatAttachment?>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.TrackUpload(upload.Task);
        Assert.True(vm.IsUploading);

        vm.Draft = "screenshot";
        var sending = vm.SendDraftAsync(TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Empty(connection.SentOfType(WireTypes.GcSend));
        upload.SetResult(new ChatAttachment("blob", "cd34") { Label = "shot.png", MediaType = "image/png" });
        var request = await AwaitRequestAsync(connection, WireTypes.GcSend);
        connection.Push(new Envelope(1, WireTypes.GcSend, EnvelopeKind.Response, null, request.Id, null, null,
            DateTimeOffset.UnixEpoch, transport.Codec.EncodePayload(new GcSendResult(4, 4))));
        await sending;

        Assert.Equal("cd34", Assert.Single(transport.Codec.DecodePayload<GcSend>(request).Refs!).Id);
        Assert.False(vm.IsUploading);
    }

    [Fact]
    public void Timeline_lines_carry_the_message_refs_as_attachments()
    {
        var (_, session, timeline) = NewSession();
        timeline.Apply(new WireGcMessage(_gc, 1, 1, Guid.NewGuid(), _author, "see", DateTimeOffset.UnixEpoch, false, [], null,
            Refs: [new WireEntryRef("pr", "https://github.com/o/r/pull/7", "{}"), new WireEntryRef("task", "x", "{\"title\":\"T\"}")]));

        using var vm = new ChatViewModel(session);

        var line = Assert.Single(vm.Lines);
        Assert.True(line.HasAttachments);
        Assert.Equal(["pr", "task"], line.Attachments.Select(a => a.Kind));
    }
}
