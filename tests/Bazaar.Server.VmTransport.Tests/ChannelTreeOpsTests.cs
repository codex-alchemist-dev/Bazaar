using System.Security.Cryptography;
using Bazaar.Contracts.Vms;

namespace Bazaar.Server.VmTransport.Tests;

/// <summary>ListTree and DeleteTree (protocol version 4) through the real guest agent over the loopback transport, plus hand-driven bad answers.</summary>
public class ChannelTreeOpsTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task A_listing_returns_regular_files_recursively_with_hashes_in_ordinal_order()
    {
        await using var rig = await AgentRig.StartAsync();
        Directory.CreateDirectory(rig.Root.Combine("p/Default/sub"));
        Directory.CreateDirectory(rig.Root.Combine("p/empty"));
        await File.WriteAllTextAsync(rig.Root.Combine("p/Default/Cookies"), "abc", _ct);
        await File.WriteAllTextAsync(rig.Root.Combine("p/Default/sub/x"), "xyz", _ct);
        await File.WriteAllTextAsync(rig.Root.Combine("p/a"), "", _ct);

        var page = await rig.Channel.ListTreeAsync(rig.Root.Combine("p"), "", _ct).WithinAsync();

        Assert.False(page.More);
        Assert.Equal(
            [new GuestTreeFile("Default/Cookies", 3, Sha("abc")), new GuestTreeFile("Default/sub/x", 3, Sha("xyz")), new GuestTreeFile("a", 0, Sha(""))],
            page.Files);
    }

    [Fact]
    public async Task A_listing_pages_with_a_cursor_and_covers_every_file_once()
    {
        await using var rig = await AgentRig.StartAsync();
        Directory.CreateDirectory(rig.Root.Combine("p"));
        var names = Enumerable.Range(0, 3500).Select(i => $"{i:D5}_" + new string('n', 200)).ToList();
        foreach (var name in names)
        {
            await File.WriteAllTextAsync(rig.Root.Combine("p/" + name), "1", _ct);
        }

        var seen = new List<string>();
        var after = "";
        var pages = 0;
        while (true)
        {
            var page = await rig.Channel.ListTreeAsync(rig.Root.Combine("p"), after, _ct).WithinAsync();
            pages++;
            seen.AddRange(page.Files.Select(f => f.Path));
            if (!page.More)
            {
                break;
            }

            after = page.Files[^1].Path;
        }

        Assert.True(pages > 1, "The listing should not fit one page.");
        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal), seen);
    }

    [Fact]
    public async Task A_listing_does_not_follow_or_list_links()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Creates symbolic links.");
        await using var rig = await AgentRig.StartAsync();
        using var outside = new TempRoot();
        await File.WriteAllTextAsync(outside.Combine("secret"), "s", _ct);
        Directory.CreateDirectory(rig.Root.Combine("p"));
        await File.WriteAllTextAsync(rig.Root.Combine("p/real"), "r", _ct);
        File.CreateSymbolicLink(rig.Root.Combine("p/linkfile"), outside.Combine("secret"));
        File.CreateSymbolicLink(rig.Root.Combine("p/linkdir"), outside.Root);

        var page = await rig.Channel.ListTreeAsync(rig.Root.Combine("p"), "", _ct).WithinAsync();

        Assert.Equal(["real"], page.Files.Select(f => f.Path));
    }

    [Fact]
    public async Task A_listing_outside_the_roots_or_of_a_missing_directory_fails_and_the_channel_stays_usable()
    {
        await using var rig = await AgentRig.StartAsync();
        using var outside = new TempRoot();

        await Assert.ThrowsAsync<GuestFileException>(() => rig.Channel.ListTreeAsync(outside.Root, "", _ct).WithinAsync());
        await Assert.ThrowsAsync<GuestFileException>(() => rig.Channel.ListTreeAsync(rig.Root.Combine("nope"), "", _ct).WithinAsync());
        await Assert.ThrowsAsync<GuestFileException>(() => rig.Channel.ListTreeAsync("relative/dir", "", _ct).WithinAsync());
        Assert.Equal(GuestChannelState.Open, rig.Channel.State);
    }

    [Fact]
    public async Task Delete_tree_removes_the_directory_and_is_idempotent()
    {
        await using var rig = await AgentRig.StartAsync();
        Directory.CreateDirectory(rig.Root.Combine("p/a/b"));
        await File.WriteAllTextAsync(rig.Root.Combine("p/a/b/f"), "x", _ct);

        await rig.Channel.DeleteTreeAsync(rig.Root.Combine("p"), _ct).WithinAsync();
        await rig.Channel.DeleteTreeAsync(rig.Root.Combine("p"), _ct).WithinAsync();

        Assert.False(Directory.Exists(rig.Root.Combine("p")));
    }

    [Fact]
    public async Task Delete_tree_refuses_a_root_a_file_and_a_path_outside_the_roots()
    {
        await using var rig = await AgentRig.StartAsync();
        using var outside = new TempRoot();
        await File.WriteAllTextAsync(rig.Root.Combine("file"), "x", _ct);
        await File.WriteAllTextAsync(outside.Combine("keep"), "x", _ct);

        await Assert.ThrowsAsync<GuestFileException>(() => rig.Channel.DeleteTreeAsync(rig.Root.Root, _ct).WithinAsync());
        await Assert.ThrowsAsync<GuestFileException>(() => rig.Channel.DeleteTreeAsync(rig.Root.Combine("file"), _ct).WithinAsync());
        await Assert.ThrowsAsync<GuestFileException>(() => rig.Channel.DeleteTreeAsync(outside.Root, _ct).WithinAsync());
        await Assert.ThrowsAsync<GuestFileException>(() => rig.Channel.DeleteTreeAsync(rig.Root.Combine("../escape"), _ct).WithinAsync());

        Assert.True(File.Exists(rig.Root.Combine("file")));
        Assert.True(File.Exists(outside.Combine("keep")));
        Assert.Equal(GuestChannelState.Open, rig.Channel.State);
    }

    [Fact]
    public async Task Delete_tree_removes_a_link_inside_the_tree_and_never_its_target()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Creates symbolic links.");
        await using var rig = await AgentRig.StartAsync();
        using var outside = new TempRoot();
        await File.WriteAllTextAsync(outside.Combine("keep"), "x", _ct);
        Directory.CreateDirectory(rig.Root.Combine("p"));
        File.CreateSymbolicLink(rig.Root.Combine("p/out"), outside.Root);

        await rig.Channel.DeleteTreeAsync(rig.Root.Combine("p"), _ct).WithinAsync();

        Assert.False(Directory.Exists(rig.Root.Combine("p")));
        Assert.True(File.Exists(outside.Combine("keep")));
    }

    [Fact]
    public async Task A_guest_that_predates_protocol_four_is_refused_before_anything_is_sent()
    {
        var rig = await ManualRig.ConnectAsync();
        await using (rig)
        {
            await rig.SendAsync(new Hello("0.0.9", AgentRig.VmId, AgentRig.Nonce, 3));
            await using var channel = await GuestChannel.OpenAsync(rig.Connection, new GuestHandshake(AgentRig.VmId, AgentRig.Nonce));

            var ex = await Assert.ThrowsAsync<NotSupportedException>(() => channel.ListTreeAsync("/x", "", _ct));
            Assert.Contains("version 4", ex.Message, StringComparison.Ordinal);
            await Assert.ThrowsAsync<NotSupportedException>(() => channel.DeleteTreeAsync("/x", _ct));
            Assert.Equal(GuestChannelState.Open, channel.State);
        }
    }

    [Fact]
    public async Task A_path_over_the_length_limit_is_refused_by_the_host()
    {
        await using var rig = await AgentRig.StartAsync();
        var tooLong = "/" + new string('a', GuestPathRules.MaxPathChars + 1);

        await Assert.ThrowsAsync<ArgumentException>(() => rig.Channel.ListTreeAsync(tooLong, "", _ct));
        await Assert.ThrowsAsync<ArgumentException>(() => rig.Channel.DeleteTreeAsync(tooLong, _ct));
        Assert.Equal(GuestChannelState.Open, rig.Channel.State);
    }

    [Fact]
    public async Task A_good_page_is_accepted()
    {
        var (rig, channel) = await ManualRig.OpenAsync();
        await using (rig)
        await using (channel)
        {
            var list = channel.ListTreeAsync("/d", "a", _ct);
            var request = await rig.ReceiveAsync<ListTree>();
            Assert.Equal("a", request.After);
            await rig.SendAsync(new ListTreeResult("/d", [new GuestTreeEntry("b", 1, Sha("1")), new GuestTreeEntry("c/d", 2, Sha("22"))], true));

            var page = await list.WithinAsync();
            Assert.True(page.More);
            Assert.Equal(2, page.Files.Count);
        }
    }

    [Theory]
    [InlineData("../up", 1, "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("/abs", 1, "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("", 1, "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("ok", -1, "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("ok", 1, "ABCDEF0000000000000000000000000000000000000000000000000000000000")]
    [InlineData("ok", 1, "abc")]
    [InlineData("a", 1, "0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task A_listing_with_a_bad_entry_faults_the_channel(string path, long size, string hash)
    {
        var (rig, channel) = await ManualRig.OpenAsync();
        await using (rig)
        await using (channel)
        {
            // The cursor is "a", so even the well-formed entry "a" is out of order.
            var list = channel.ListTreeAsync("/d", "a", _ct);
            await rig.ReceiveAsync<ListTree>();
            await rig.SendAsync(new ListTreeResult("/d", [new GuestTreeEntry(path, size, hash)], false));

            await Assert.ThrowsAsync<GuestChannelException>(() => list.WithinAsync());
            Assert.Equal(GuestChannelState.Faulted, channel.State);
        }
    }

    [Fact]
    public async Task Entries_that_are_not_strictly_ascending_or_a_more_page_with_no_entries_fault_the_channel()
    {
        var zero = new string('0', 64);
        var (rig, channel) = await ManualRig.OpenAsync();
        await using (rig)
        await using (channel)
        {
            var list = channel.ListTreeAsync("/d", "", _ct);
            await rig.ReceiveAsync<ListTree>();
            await rig.SendAsync(new ListTreeResult("/d", [new GuestTreeEntry("b", 1, zero), new GuestTreeEntry("a", 1, zero)], false));
            await Assert.ThrowsAsync<GuestChannelException>(() => list.WithinAsync());
        }

        var (rig2, channel2) = await ManualRig.OpenAsync();
        await using (rig2)
        await using (channel2)
        {
            var list = channel2.ListTreeAsync("/d", "", _ct);
            await rig2.ReceiveAsync<ListTree>();
            await rig2.SendAsync(new ListTreeResult("/d", [], true));
            await Assert.ThrowsAsync<GuestChannelException>(() => list.WithinAsync());
            Assert.Equal(GuestChannelState.Faulted, channel2.State);
        }
    }

    [Fact]
    public async Task An_answer_for_another_directory_faults_the_channel()
    {
        var (rig, channel) = await ManualRig.OpenAsync();
        await using (rig)
        await using (channel)
        {
            var delete = channel.DeleteTreeAsync("/d", _ct);
            await rig.ReceiveAsync<DeleteTree>();
            await rig.SendAsync(new DeleteTreeResult("/other", true));

            await Assert.ThrowsAsync<GuestChannelException>(() => delete.WithinAsync());
            Assert.Equal(GuestChannelState.Faulted, channel.State);
        }
    }
}
