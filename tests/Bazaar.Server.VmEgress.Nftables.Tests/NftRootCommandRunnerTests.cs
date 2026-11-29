using Bazaar.Server.VmEgress.Enforcers;

namespace Bazaar.Server.VmEgress.Nftables.Tests;

public class NftRootCommandRunnerTests
{
    [Theory]
    [InlineData("-f", "-")]
    [InlineData("list", "table", "bridge", "bazaar_egress_a1")]
    [InlineData("list", "table", "bridge", "bazaar_egress_h0123456789abcdef0123456789abcde")]
    public async Task Allowed_argument_lists_reach_the_host_runner_as_nft(params string[] args)
    {
        var host = new FakeHostRunner();

        await new NftRootCommandRunner(host).RunAsync(new RootCommand(args, "stdin text"));

        var command = Assert.Single(host.Commands);
        Assert.Equal(HostTool.Nft, command.Tool);
        Assert.Equal(args, command.Arguments);
        Assert.Equal("stdin text", command.StandardInput);
    }

    [Theory]
    [InlineData("flush", "ruleset")]
    [InlineData("-f", "/etc/nftables.conf")]
    [InlineData("-f", "-", "extra")]
    [InlineData("-f")]
    [InlineData("list", "ruleset")]
    [InlineData("list", "table", "inet", "bazaar_egress_a1")]
    [InlineData("list", "table", "bridge", "filter")]
    [InlineData("list", "table", "bridge", "bazaar_egress_a1; flush ruleset")]
    [InlineData("list", "table", "bridge", "bazaar_egress_a1\n")]
    [InlineData("list", "table", "bridge", "bazaar_egress_")]
    [InlineData("--json", "list", "ruleset")]
    public async Task Any_other_argument_list_is_refused_before_a_process_runs(params string[] args)
    {
        var host = new FakeHostRunner();

        await Assert.ThrowsAsync<ArgumentException>(() => new NftRootCommandRunner(host).RunAsync(new RootCommand(args, string.Empty)));

        Assert.Empty(host.Commands);
    }
}
