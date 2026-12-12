using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.WorkLife.Cover.Tests;

public sealed class CoverPassTests
{
    private sealed class FakeWorld : ICoverWorld
    {
        public readonly List<CoverItem> Items = [];
        public readonly Dictionary<Guid, Guid?> Covers = [];
        public readonly HashSet<Guid> NonMembers = [];
        public readonly List<(CoverItem Item, Guid Cover, string Key)> HandOvers = [];
        public readonly List<(CoverItem Item, string Key)> Notices = [];
        public readonly List<Guid> Completed = [];

        public Task<IReadOnlyList<CoverItem>> ListWaitingMentionsAsync(int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CoverItem>>([.. Items.Where(i => !Completed.Contains(i.ItemId)).Take(limit)]);

        public Task<Guid?> ResolveCoverAsync(Guid agentId, CancellationToken ct) => Task.FromResult(Covers.GetValueOrDefault(agentId));

        public Task<(string Name, bool IsMember)> CoverInGcAsync(Guid coverId, Guid gcId, CancellationToken ct) =>
            Task.FromResult(("Cora", !NonMembers.Contains(coverId)));

        public Task<bool> PostHandOverAsync(CoverItem item, Guid coverId, string coverName, string key, CancellationToken ct)
        {
            HandOvers.Add((item, coverId, key));
            return Task.FromResult(true);
        }

        public Task<bool> PostNoticeAsync(CoverItem item, string key, CancellationToken ct)
        {
            Notices.Add((item, key));
            return Task.FromResult(true);
        }

        public Task<bool> CompleteAsync(CoverItem item, CancellationToken ct)
        {
            Completed.Add(item.ItemId);
            return Task.FromResult(true);
        }
    }

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-12T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly FakeWorld _world = new();
    private readonly CoverOptions _options = new() { Enabled = true, NoticeAfter = TimeSpan.FromHours(4) };

    private CoverPass Pass() => new(_world, _options, _time);

    private CoverItem Item(Guid? agent = null, long seq = 7, string reason = CoverWorld.OnVacation)
    {
        var item = new CoverItem(Guid.CreateVersion7(), agent ?? Guid.NewGuid(), "Eli", Guid.NewGuid(), seq, reason);
        _world.Items.Add(item);
        return item;
    }

    [Fact]
    public async Task A_mention_for_an_agent_on_vacation_goes_to_its_cover_in_the_gc_and_the_primarys_item_is_done()
    {
        var item = Item();
        var cover = Guid.NewGuid();
        _world.Covers[item.AgentId] = cover;
        using var pass = Pass();

        var result = await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, result.HandedOn);
        var handOver = Assert.Single(_world.HandOvers);
        Assert.Equal(cover, handOver.Cover);
        Assert.Equal(CoverPass.HandOverKey(item), handOver.Key);
        Assert.Equal([item.ItemId], _world.Completed);
        Assert.Empty(_world.Notices);
    }

    [Fact]
    public async Task A_cover_that_is_not_a_member_of_the_gc_is_not_asked_and_the_item_waits()
    {
        var item = Item();
        var cover = Guid.NewGuid();
        _world.Covers[item.AgentId] = cover;
        _world.NonMembers.Add(cover);
        using var pass = Pass();

        var result = await pass.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new CoverPassResult(0, 0, 1), result);
        Assert.Empty(_world.HandOvers);
        Assert.Empty(_world.Completed);
    }

    [Fact]
    public async Task With_nobody_to_cover_a_notice_is_posted_once_after_the_notice_hours_and_the_item_stays()
    {
        var item = Item(reason: CoverWorld.Retired);
        using var pass = Pass();

        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Notices);
        _time.Advance(TimeSpan.FromHours(3));
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Notices);
        _time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Notices);
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).Notices);

        var notice = Assert.Single(_world.Notices);
        Assert.Equal(CoverPass.NoticeKey(item), notice.Key);
        Assert.Empty(_world.Completed);
    }

    [Fact]
    public async Task The_documented_NoticeHours_key_binds_and_wins_over_NoticeAfter()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Bazaar:WorkLife:CoverMentions:NoticeHours"] = "1" })
            .Build();
        var bound = new CoverOptions();
        configuration.GetSection(CoverOptions.SectionName).Bind(bound);
        Assert.Equal(TimeSpan.FromHours(1), bound.EffectiveNotice);

        _options.NoticeHours = 1;
        Item(reason: CoverWorld.Retired);
        using var pass = Pass();
        await pass.RunAsync(TestContext.Current.CancellationToken);
        _time.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).Notices);
    }

    [Fact]
    public async Task One_pass_hands_on_at_most_the_pass_cap_and_one_cover_at_most_the_hourly_cap()
    {
        _options.MaxItemsPerPass = 2;
        var cover = Guid.NewGuid();
        var agent = Guid.NewGuid();
        _world.Covers[agent] = cover;
        for (var i = 0; i < 4; i++)
        {
            Item(agent, seq: i + 1);
        }

        using var pass = Pass();
        Assert.Equal(2, (await pass.RunAsync(TestContext.Current.CancellationToken)).HandedOn);
        Assert.Equal(2, (await pass.RunAsync(TestContext.Current.CancellationToken)).HandedOn);

        _options.MaxItemsPerCoverPerHour = 4;
        var other = Item(agent, seq: 9);
        Assert.Equal(0, (await pass.RunAsync(TestContext.Current.CancellationToken)).HandedOn);
        _time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, (await pass.RunAsync(TestContext.Current.CancellationToken)).HandedOn);
        Assert.Contains(other.ItemId, _world.Completed);
    }

    [Fact]
    public void The_handover_message_mentions_only_the_cover_and_says_who_it_covers_for()
    {
        var item = new CoverItem(Guid.NewGuid(), Guid.NewGuid(), "Eli", Guid.NewGuid(), 12, CoverWorld.OnVacation);
        var cover = Guid.NewGuid();

        var parts = CoverText.HandOver(item, cover, "Cora");

        Assert.Equal(cover, Assert.IsType<Bazaar.Server.GcPing.MentionPart>(parts[0]).PrincipalId);
        var text = Assert.IsType<Bazaar.Server.GcPing.TextPart>(parts[1]).Value;
        Assert.Contains("covering for Eli (on vacation)", text, StringComparison.Ordinal);
        Assert.Contains("line 12", text, StringComparison.Ordinal);
        Assert.Contains("\"Covering for Eli:\"", text, StringComparison.Ordinal);
        Assert.Single(CoverText.NoCover(item));
    }

    [Fact]
    public void Options_reject_values_that_cannot_work()
    {
        Assert.Throws<ArgumentException>(() => new CoverOptions { PassInterval = TimeSpan.Zero }.Validate());
        Assert.Throws<ArgumentException>(() => new CoverOptions { MaxItemsPerPass = 0 }.Validate());
        new CoverOptions().Validate();
    }
}
