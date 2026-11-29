using System.Net;

namespace Bazaar.Server.VmEgress.Nftables.Tests;

public class RuleGeneratorTests
{
    private static EgressRules Rules(string address, int port) => new(["example.com"], IPAddress.Parse(address), port);

    [Theory]
    [InlineData("agent1\n", "vnet3")]
    [InlineData("agent1", "vnet3\n")]
    public void Nftables_names_with_a_trailing_newline_are_rejected(string tag, string iface)
    {
        Assert.ThrowsAny<ArgumentException>(() => NftablesRuleset.Generate(tag, iface, Rules("10.99.0.1", 3128)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(70000)]
    public void Rules_need_a_bound_port(int port)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NftablesRuleset.Generate("a1", "tap0", Rules("10.0.0.1", port)));
    }

    [Fact]
    public void Nftables_ipv4_golden()
    {
        var text = NftablesRuleset.Generate("agent1", "vnet3", Rules("10.99.0.1", 3128));

        const string expected = """
            add table bridge bazaar_egress_agent1
            delete table bridge bazaar_egress_agent1
            table bridge bazaar_egress_agent1 {
              chain input {
                type filter hook input priority -200; policy accept;
                iifname "vnet3" ct state established,related accept
                iifname "vnet3" ether type arp accept
                iifname "vnet3" ip daddr 10.99.0.1 tcp dport 3128 accept
                iifname "vnet3" drop
              }
              chain output {
                type filter hook output priority -200; policy accept;
                oifname "vnet3" ct state established,related accept
                oifname "vnet3" ether type arp accept
                oifname "vnet3" ip saddr 10.99.0.1 tcp sport 3128 accept
                oifname "vnet3" drop
              }
              chain forward {
                type filter hook forward priority -200; policy accept;
                iifname "vnet3" drop
                oifname "vnet3" drop
              }
            }

            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void Nftables_ipv6_proxy_uses_ip6_matches()
    {
        var text = NftablesRuleset.Generate("agent1", "vnet3", Rules("fd00::1", 3128));

        Assert.Contains("iifname \"vnet3\" ip6 daddr fd00::1 tcp dport 3128 accept", text, StringComparison.Ordinal);
        Assert.Contains("oifname \"vnet3\" ip6 saddr fd00::1 tcp sport 3128 accept", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" ip daddr", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Nftables_block_all_golden()
    {
        var text = NftablesRuleset.GenerateBlockAll("agent1", "vnet3");

        const string expected = """
            add table bridge bazaar_egress_agent1
            delete table bridge bazaar_egress_agent1
            table bridge bazaar_egress_agent1 {
              chain input {
                type filter hook input priority -200; policy accept;
                iifname "vnet3" drop
              }
              chain output {
                type filter hook output priority -200; policy accept;
                oifname "vnet3" drop
              }
              chain forward {
                type filter hook forward priority -200; policy accept;
                iifname "vnet3" drop
                oifname "vnet3" drop
              }
            }

            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), text);
        Assert.DoesNotContain("accept\n", text.Replace("policy accept;", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vnet3\" drop; flush ruleset; \"")]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("averyveryverylongname0")]
    public void Nftables_interface_names_with_odd_characters_are_refused(string iface)
    {
        Assert.Throws<ArgumentException>(() => NftablesRuleset.Generate("a1", iface, Rules("10.0.0.1", 3128)));
        Assert.Throws<ArgumentException>(() => NftablesRuleset.GenerateBlockAll("a1", iface));
    }

    [Theory]
    [InlineData("a1 { }")]
    [InlineData("")]
    [InlineData("a-b")]
    public void Nftables_agent_tags_with_odd_characters_are_refused(string tag)
    {
        Assert.Throws<ArgumentException>(() => NftablesRuleset.Generate(tag, "vnet3", Rules("10.0.0.1", 3128)));
    }
}
