using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Bazaar.Client.Abstractions;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Client.Chat;
using Bazaar.Client.Chat.Abstractions;
using Bazaar.Client.Motion.Avalonia;
using Bazaar.Contracts.Wire;

namespace Bazaar.Client.Gc.Tests;

/// <summary>
/// The DM peer the rail shows, from what the wire already carries (<c>gc.members</c> and the caller's id from <c>welcome</c>; doc 100
/// section 4, Rail), and the one member hue shared by the rail and the chat (doc 101 section 1.1).
/// </summary>
public sealed class GcRailPeersTests
{
    private static readonly Guid _me = Guid.Parse("0196a6f0-0000-7000-8000-000000000301", CultureInfo.InvariantCulture);
    private static readonly Guid _charles = Guid.Parse("0196a6f0-0000-7000-8000-000000000302", CultureInfo.InvariantCulture);
    private static readonly Guid _dm = Guid.Parse("0196a6f0-0000-7000-8000-000000000311", CultureInfo.InvariantCulture);
    private static readonly Guid _odd = Guid.Parse("0196a6f0-0000-7000-8000-000000000312", CultureInfo.InvariantCulture);
    private static readonly Guid _broken = Guid.Parse("0196a6f0-0000-7000-8000-000000000313", CultureInfo.InvariantCulture);
    private static readonly Guid _group = Guid.Parse("0196a6f0-0000-7000-8000-000000000314", CultureInfo.InvariantCulture);

    private static GcListReply Reply() => new(
        [
            new GcListItem(_dm, "Charles", "dm", 2, 3, null),
            new GcListItem(_odd, "Odd", "dm", 3, 1, null),
            new GcListItem(_broken, "Broken", "dm", 2, 1, null),
            new GcListItem(_group, "general", "general", 5, 9, null),
        ],
        false,
        null);

    private static Task<GcMembersReply> Members(Guid gc, CancellationToken ct) => gc switch
    {
        _ when gc == _dm => Task.FromResult(new GcMembersReply([new GcMemberItem(_me, "Dom", "human", "member"), new GcMemberItem(_charles, "Charles", "agent", "member")])),
        _ when gc == _odd => Task.FromResult(new GcMembersReply([new GcMemberItem(_me, "Dom", "human", "member"), new GcMemberItem(Guid.NewGuid(), "A", "human", "member"), new GcMemberItem(Guid.NewGuid(), "B", "human", "member")])),
        _ when gc == _broken => throw new WireRequestException(new WireError("not_found", "no", null)),
        _ => throw new InvalidOperationException("a group is never asked"),
    };

    [Fact]
    public async Task A_dm_peer_is_the_other_member_with_their_kind()
    {
        var peers = await GcRailPeers.FindAsync(Reply(), _me, Members, TestContext.Current.CancellationToken);

        var peer = Assert.Single(peers).Value;
        Assert.Equal(new GcRailMember(_charles, "Charles", true), peer);
        Assert.Equal(MemberHue.IndexOf(_charles), peer.HueIndex);
    }

    [Fact]
    public async Task Without_the_callers_id_no_peer_is_guessed()
    {
        Assert.Empty(await GcRailPeers.FindAsync(Reply(), null, Members, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_dms_are_asked_together_and_one_failing_lookup_only_loses_its_own_face()
    {
        var lost = Guid.Parse("0196a6f0-0000-7000-8000-000000000315", CultureInfo.InvariantCulture);
        var garbled = Guid.Parse("0196a6f0-0000-7000-8000-000000000316", CultureInfo.InvariantCulture);
        var reply = new GcListReply(
            [new GcListItem(lost, "Lost", "dm", 2, 1, null), new GcListItem(garbled, "Garbled", "dm", 2, 1, null), new GcListItem(_dm, "Charles", "dm", 2, 3, null)],
            false,
            null);
        // Every request waits until all three are in flight, so a lookup that ran them one after another would never finish.
        var allAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int asked = 0;
        async Task<GcMembersReply> Members(Guid gc, CancellationToken ct)
        {
            if (Interlocked.Increment(ref asked) == 3) allAsked.TrySetResult();
            await allAsked.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            if (gc == lost) throw new TaskCanceledException("the connection dropped");
            if (gc == garbled) throw new FormatException("the reply would not decode");
            return new GcMembersReply([new GcMemberItem(_me, "Dom", "human", "member"), new GcMemberItem(_charles, "Charles", "agent", "member")]);
        }

        var peers = await GcRailPeers.FindAsync(reply, _me, Members, TestContext.Current.CancellationToken);

        var peer = Assert.Single(peers);
        Assert.Equal(_dm, peer.Key);
        Assert.Equal(_charles, peer.Value.PrincipalId);
    }

    [Fact]
    public void Applying_a_feed_puts_the_peer_on_its_row()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        var reply = Reply();

        list.Apply(new GcRailFeed(reply, new Dictionary<Guid, GcRailMember> { [_dm] = new(_charles, "Charles", true) }));

        Assert.Equal(_charles, list.Items.Single(i => i.GcId == _dm).Peer?.PrincipalId);
        Assert.Null(list.Items.Single(i => i.GcId == _odd).Peer);
        Assert.Equal(4, list.Items.Count);
    }

    [Fact]
    public async Task Loading_a_feed_applies_it_and_a_failure_says_so()
    {
        var list = new GcListViewModel(_ => null, _ => null);
        await list.LoadAsync(_ => Task.FromResult(new GcRailFeed(Reply(), new Dictionary<Guid, GcRailMember>())), action => action(), TestContext.Current.CancellationToken);
        Assert.Equal(4, list.Items.Count);

        Func<CancellationToken, Task<GcRailFeed>> failing = _ => throw new IOException("down");
        await list.LoadAsync(failing, action => action(), TestContext.Current.CancellationToken);
        Assert.Equal(GcListViewModel.StatusFailed, list.Status);
    }

    [AvaloniaFact]
    public void The_rail_avatar_and_the_chat_row_draw_one_hue_for_one_member()
    {
        using var theme = new BundledTheme("void");
        var row = new GcListItemViewModel(_dm, "Charles", "dm", true, "DM", 2, 0, null, false) { Peer = new GcRailMember(_charles, "Charles", true) };
        var railRow = GcListView.Row(row, DateTimeOffset.UnixEpoch);
        var chatRow = new ChatMessageRow { DataContext = new ChatLine(1, _charles, "Charles [agent]", "09:00", "hi", false, false) };
        var window = new Window { Content = new StackPanel { Children = { railRow, chatRow } } };
        window.Show();

        string token = ThemeVisuals.HueToken(MemberHue.IndexOf(_charles));
        Assert.Equal(token, chatRow.StrokeToken);
        Assert.Equal(token, chatRow.Avatar.RingToken);
        var ring = railRow.GetLogicalDescendants().OfType<Border>().First(b => b.BorderBrush is not null && b.BorderThickness.Left > 0);
        Assert.Equal(theme.Colour(token), ((global::Avalonia.Media.ISolidColorBrush)ring.BorderBrush!).Color);
        window.Close();
    }
}
