using Bazaar.Server.Council;
using Bazaar.Server.Council.GcLine;
using Bazaar.Server.Council.Service;
using Bazaar.Server.Council.Tests.Service;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.GcPing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Council.Tests.GcLine;

/// <summary>Doc 10 "Visible vote line" [PROPOSED]: a vote opening is a message in the GC that mentions the voters; ballots stay sealed.</summary>
public class CouncilVoteLineTests
{
    private static readonly Guid _ada = Guid.NewGuid();
    private static readonly Guid _cal = Guid.NewGuid();
    private static readonly Guid _dot = Guid.NewGuid();
    private static readonly Guid _eve = Guid.NewGuid();

    private sealed record Post(Guid GcId, Guid SealAs, string Key, IReadOnlyList<PingPart> Parts)
    {
        public string Text => string.Concat(Parts.Select(p => p switch { TextPart t => t.Value, MentionPart m => "@" + m.PrincipalId.ToString("N"), _ => string.Empty }));

        public IEnumerable<Guid> Mentioned => Parts.OfType<MentionPart>().Select(m => m.PrincipalId);
    }

    private sealed class RecordingPinger : IGcPinger
    {
        public List<Post> Posts { get; } = [];

        public bool Throw { get; set; }

        public Task<GcMentionRoster> MembersAsync(Guid gcId, CancellationToken ct) => throw new NotSupportedException();

        public Task<PingResult> PostAsync(Guid gcId, Guid sealAsAgentId, string key, IReadOnlyList<PingPart> parts, CancellationToken ct)
        {
            if (Throw)
            {
                throw new InvalidOperationException("gc down");
            }

            if (Posts.Any(p => p.Key == key))
            {
                return Task.FromResult(new PingResult(true, true, 1, [], []));
            }

            Posts.Add(new Post(gcId, sealAsAgentId, key, parts));
            return Task.FromResult(new PingResult(true, false, Posts.Count, [], []));
        }

        public Task<bool> JoinAsync(Guid gcId, Guid principalId, string key, CancellationToken ct) => throw new NotSupportedException();
    }

    private static (CouncilHarness H, RecordingPinger Pinger, CouncilService Service) NewRig()
    {
        var h = new CouncilHarness();
        h.AddAgents(_ada.ToString("D"), _cal.ToString("D"), _dot.ToString("D"), _eve.ToString("D"));
        var pinger = new RecordingPinger();
        var service = new CouncilService(
            h.Store, h.Events, h.Membership, h.Options, h.Clock, h.Writer, null, null, null, NullLogger<CouncilService>.Instance, h.Store.Cipher,
            announcers: [new GcVoteAnnouncer(() => pinger)]);
        return (h, pinger, service);
    }

    [Fact]
    public async Task Opening_a_vote_posts_one_line_in_its_GC_that_mentions_every_voter_and_not_the_proposer()
    {
        var (h, pinger, service) = NewRig();

        var voteId = await service.OpenAsync(_ada.ToString("D"), h.Motion(proposer: _ada.ToString("D")), CancellationToken.None);

        var post = Assert.Single(pinger.Posts);
        Assert.Equal(h.GcId, post.GcId);
        Assert.Equal(_ada, post.SealAs);
        Assert.Equal($"council-vote:{voteId:D}:independent", post.Key);
        Assert.Equal(new HashSet<Guid> { _cal, _dot, _eve }, post.Mentioned.ToHashSet());
        Assert.DoesNotContain(_ada, post.Mentioned);
        Assert.StartsWith("vote open ", post.Text, StringComparison.Ordinal);
        Assert.Contains("task/42", post.Text, StringComparison.Ordinal);
        Assert.Contains("sealed", post.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ballots_never_reach_the_GC_and_the_reveal_and_decision_get_their_own_lines_with_counts_only()
    {
        var (h, pinger, service) = NewRig();
        var voteId = await service.OpenAsync(_ada.ToString("D"), h.Motion(proposer: _ada.ToString("D")), CancellationToken.None);

        await service.SubmitBallotAsync(voteId, _cal.ToString("D"), Ballots.Independent(_cal.ToString("D"), "yes"), CancellationToken.None);
        await service.SubmitBallotAsync(voteId, _dot.ToString("D"), Ballots.Independent(_dot.ToString("D"), "yes"), CancellationToken.None);
        Assert.Single(pinger.Posts);

        await service.SubmitBallotAsync(voteId, _eve.ToString("D"), Ballots.Independent(_eve.ToString("D"), "no"), CancellationToken.None);

        Assert.Equal(
            [$"council-vote:{voteId:D}:independent", $"council-vote:{voteId:D}:revealed", $"council-vote:{voteId:D}:decided"],
            pinger.Posts.Select(p => p.Key).ToArray());
        var revealed = pinger.Posts[1];
        Assert.StartsWith("vote result ", revealed.Text, StringComparison.Ordinal);
        Assert.Equal([_ada], revealed.Mentioned.ToArray());
        Assert.Contains("yes 2 / no 1", revealed.Text, StringComparison.Ordinal);
        var decided = pinger.Posts[2];
        Assert.StartsWith("vote decided ", decided.Text, StringComparison.Ordinal);
        Assert.Equal([_ada], decided.Mentioned.ToArray());
        Assert.Contains("yes (yes 2 / no 1), by the tally.", decided.Text, StringComparison.Ordinal);
        Assert.All(pinger.Posts, p => Assert.DoesNotContain(Ballots.Reasoning, p.Text, StringComparison.Ordinal));
        // The result lines name no voter at all: not who voted, not who voted what.
        Assert.All(pinger.Posts.Skip(1), p => Assert.Equal([_ada], p.Mentioned.ToArray()));
    }

    [Fact]
    public async Task A_split_on_a_bigger_change_gets_a_follow_up_line_and_a_split_after_it_an_escalation_line()
    {
        var (h, pinger, service) = NewRig();
        var voteId = await service.OpenAsync(_ada.ToString("D"), h.Motion(proposer: _ada.ToString("D"), motionClass: MotionClass.BiggerChange), CancellationToken.None);

        await service.SubmitBallotAsync(voteId, _cal.ToString("D"), Ballots.Independent(_cal.ToString("D"), "yes"), CancellationToken.None);
        await service.SubmitBallotAsync(voteId, _dot.ToString("D"), Ballots.Independent(_dot.ToString("D"), "yes"), CancellationToken.None);
        await service.SubmitBallotAsync(voteId, _eve.ToString("D"), Ballots.Independent(_eve.ToString("D"), "no"), CancellationToken.None);

        Assert.Equal(
            [$"council-vote:{voteId:D}:independent", $"council-vote:{voteId:D}:revealed", $"council-vote:{voteId:D}:followup"],
            pinger.Posts.Select(p => p.Key).ToArray());
        Assert.StartsWith("vote follow-up open ", pinger.Posts[2].Text, StringComparison.Ordinal);

        await service.SubmitBallotAsync(voteId, _cal.ToString("D"), Ballots.FollowUp(_cal.ToString("D"), "yes"), CancellationToken.None);
        await service.SubmitBallotAsync(voteId, _dot.ToString("D"), Ballots.FollowUp(_dot.ToString("D"), "yes"), CancellationToken.None);
        await service.SubmitBallotAsync(voteId, _eve.ToString("D"), Ballots.FollowUp(_eve.ToString("D"), "no"), CancellationToken.None);

        var last = pinger.Posts[^1];
        Assert.Equal($"council-vote:{voteId:D}:escalated", last.Key);
        Assert.StartsWith("vote escalated to the owner ", last.Text, StringComparison.Ordinal);
        Assert.Equal([_ada], last.Mentioned.ToArray());
    }

    [Fact]
    public async Task A_failing_GC_does_not_undo_the_open()
    {
        var (h, pinger, service) = NewRig();
        pinger.Throw = true;

        var voteId = await service.OpenAsync(_ada.ToString("D"), h.Motion(proposer: _ada.ToString("D")), CancellationToken.None);

        Assert.Equal(VoteState.Collecting, (await h.Store.FindVoteAsync(voteId, CancellationToken.None))!.State);
    }

    [Fact]
    public async Task Without_the_ping_module_nothing_is_posted_and_the_vote_still_opens()
    {
        var h = new CouncilHarness();
        h.AddAgents(_ada.ToString("D"), _cal.ToString("D"), _dot.ToString("D"), _eve.ToString("D"));
        var service = new CouncilService(
            h.Store, h.Events, h.Membership, h.Options, h.Clock, h.Writer, null, null, null, NullLogger<CouncilService>.Instance, h.Store.Cipher,
            announcers: [new GcVoteAnnouncer(() => null)]);

        var voteId = await service.OpenAsync(_ada.ToString("D"), h.Motion(proposer: _ada.ToString("D")), CancellationToken.None);

        Assert.Equal(VoteState.Collecting, (await h.Store.FindVoteAsync(voteId, CancellationToken.None))!.State);
    }

    [Fact]
    public void The_subject_is_one_capped_line_of_plain_text()
    {
        var subject = CouncilVoteLine.Subject("a\nb\r\nc" + new string('x', 400));

        Assert.DoesNotContain('\n', subject);
        Assert.DoesNotContain('\r', subject);
        Assert.Equal(200, subject.Length);
    }
}
