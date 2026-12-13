using Bazaar.RyuseiFuda.Kanban;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.GcPing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.RyuseiFuda.AssignLine.Tests;

public sealed class GcAssignAnnouncerTests
{
    private static readonly Guid _gc = Guid.NewGuid();
    private static readonly Guid _agent = Guid.NewGuid();
    private static readonly Guid _peer = Guid.NewGuid();

    private sealed class FakePinger : IGcPinger
    {
        public List<(Guid Gc, string Key, IReadOnlyList<PingPart> Parts)> Posts { get; } = [];

        public Task<GcMentionRoster> MembersAsync(Guid gcId, CancellationToken ct) =>
            Task.FromResult(new GcMentionRoster(Guid.NewGuid(), [new GcMentionMember(_agent, "ada"), new GcMentionMember(_peer, "bob")]));

        public Task<PingResult> PostAsync(Guid gcId, Guid sealAsAgentId, string key, IReadOnlyList<PingPart> parts, CancellationToken ct)
        {
            Posts.Add((gcId, key, parts));
            return Task.FromResult(new PingResult(true, false, 1, [_agent], []));
        }

        public Task<bool> JoinAsync(Guid gcId, Guid principalId, string key, CancellationToken ct) => Task.FromResult(true);
    }

    private static string Render(IReadOnlyList<PingPart> parts) =>
        string.Concat(parts.Select(p => p switch { TextPart t => t.Value, MentionPart m => "@" + m.PrincipalId.ToString("N")[..4], _ => "" }));

    [Fact]
    public async Task Owner_assign_posts_one_line_that_mentions_the_agent_names_the_card_and_the_reason()
    {
        var pinger = new FakePinger();
        var sut = new GcAssignAnnouncer(() => pinger, NullLogger<GcAssignAnnouncer>.Instance);
        await sut.AnnounceAsync(new AssignAnnouncement(Guid.NewGuid(), _gc, "Fix login", _agent, new TaskActor(TaskActorKind.Owner, Guid.NewGuid()), AssignAnnouncementKind.Assigned, "k1", "urgent"), CancellationToken.None);

        var post = Assert.Single(pinger.Posts);
        Assert.Equal(_gc, post.Gc);
        Assert.Equal("k1", post.Key);
        Assert.Equal(_agent, Assert.IsType<MentionPart>(post.Parts[0]).PrincipalId);
        Assert.EndsWith(" assigned \"Fix login\" by the owner: urgent", Render(post.Parts));
    }

    [Fact]
    public async Task Agent_actor_is_named_by_handle_without_a_mention_and_resume_says_so()
    {
        var pinger = new FakePinger();
        var sut = new GcAssignAnnouncer(() => pinger, NullLogger<GcAssignAnnouncer>.Instance);
        await sut.AnnounceAsync(new AssignAnnouncement(Guid.NewGuid(), _gc, "Card", _agent, new TaskActor(TaskActorKind.Agent, _peer), AssignAnnouncementKind.Assigned, "k2", null), CancellationToken.None);
        await sut.AnnounceAsync(new AssignAnnouncement(Guid.NewGuid(), _gc, "Card", _agent, TaskActor.SystemActor, AssignAnnouncementKind.Resumed, "k3", "no activity on it"), CancellationToken.None);

        Assert.EndsWith(" assigned \"Card\" by bob", Render(pinger.Posts[0].Parts));
        Assert.Single(pinger.Posts[0].Parts.OfType<MentionPart>());
        Assert.EndsWith(" is asked to resume \"Card\" (still In progress): no activity on it", Render(pinger.Posts[1].Parts));
    }

    [Fact]
    public async Task Long_titles_are_clipped_and_a_missing_pinger_or_a_failure_never_throws()
    {
        var pinger = new FakePinger();
        await new GcAssignAnnouncer(() => pinger, NullLogger<GcAssignAnnouncer>.Instance).AnnounceAsync(
            new AssignAnnouncement(Guid.NewGuid(), _gc, new string('x', 500), _agent, TaskActor.SystemActor, AssignAnnouncementKind.Assigned, "k4", null), CancellationToken.None);
        Assert.True(Render(pinger.Posts[0].Parts).Length < 260);

        await new GcAssignAnnouncer(() => null, NullLogger<GcAssignAnnouncer>.Instance).AnnounceAsync(
            new AssignAnnouncement(Guid.NewGuid(), _gc, "t", _agent, TaskActor.SystemActor, AssignAnnouncementKind.Assigned, "k5", null), CancellationToken.None);
    }
}
