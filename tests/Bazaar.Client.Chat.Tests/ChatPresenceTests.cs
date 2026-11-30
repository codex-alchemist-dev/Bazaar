using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Presence.Abstractions;
using Bazaar.Contracts.Wire;
using Cdax.Testing;

namespace Bazaar.Client.Chat.Tests;

/// <summary>An agent's message carries its presence label (docs/design/23); a human's and an unknown one carry none.</summary>
public class ChatPresenceTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");
    private static readonly Guid _agent = Guid.Parse("0196a6f0-0000-7000-8000-0000000000a1");
    private static readonly Guid _human = Guid.Parse("0196a6f0-0000-7000-8000-0000000000b1");

    private sealed class FakePresence : IAgentPresenceView
    {
        public Dictionary<Guid, string> Labels { get; } = [];

        public WirePresenceRow? TryGetRow(Guid agentId) => Labels.TryGetValue(agentId, out var label)
            ? new WirePresenceRow(agentId, 1, "OnShift", [], label, "Idle", null, null, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)
            : null;

        public IReadOnlyList<WirePresenceRow> All => [];

        public event Action<Guid>? Changed;

        public void Raise(Guid id) => Changed?.Invoke(id);
    }

    private static (ChatViewModel Vm, FakePresence Presence) Build()
    {
        var transport = new FakeWireTransport();
        var members = new Dictionary<Guid, ChatMember> { [_agent] = new("Charles", IsAgent: true), [_human] = new("Dom", IsAgent: false) };
        var timeline = new ChatTimeline(members, "me", TimeZoneInfo.Utc);
        timeline.Apply(new WireGcMessage(_gc, 1, 1, Guid.NewGuid(), _agent, "from the agent", DateTimeOffset.UnixEpoch, false, [], null));
        timeline.Apply(new WireGcMessage(_gc, 2, 1, Guid.NewGuid(), _human, "from a human", DateTimeOffset.UnixEpoch, false, [], null));
        var client = new WireClient(transport, transport.Codec, new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "linux-test", DeviceClass = "linux", ClientBuild = "test" }, new FakeClock());
        var session = new GcChatSession(client, new ChatConnectionSettings(new Uri("ws://h/ws"), "t", _gc, "me"), timeline);
        var presence = new FakePresence();
        return (new ChatViewModel(session, presence: presence), presence);
    }

    [Fact]
    public void An_agents_message_shows_its_presence_label_and_follows_changes_and_a_human_has_none()
    {
        var (vm, presence) = Build();
        Assert.All(vm.Lines, l => Assert.Null(l.Presence));

        presence.Labels[_agent] = "working";
        presence.Raise(_agent);

        Assert.Equal("working", vm.Lines.Single(l => l.AuthorId == _agent).Presence);
        Assert.Null(vm.Lines.Single(l => l.AuthorId == _human).Presence);

        presence.Labels[_agent] = "unknown";
        presence.Raise(_agent);

        Assert.Null(vm.Lines.Single(l => l.AuthorId == _agent).Presence);
    }
}
