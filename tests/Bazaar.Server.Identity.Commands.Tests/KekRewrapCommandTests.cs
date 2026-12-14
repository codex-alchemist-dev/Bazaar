using Bazaar.Server.Identity.Kek;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Identity.Commands.Tests;

/// <summary>The operator's <c>kek rewrap</c> command and the KEK provider lookup it shares with the imports (doc 14).</summary>
public sealed class KekRewrapCommandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData]
    [InlineData("rewrap")]
    [InlineData("other", "--from", "file")]
    public async Task Missing_or_unknown_arguments_print_the_usage_and_exit_1(params string[] args)
    {
        var (exit, output, database) = await CommandHarness.RunAsync(new KekRewrapCommand(), Ct, args);

        Assert.Equal(1, exit);
        Assert.Contains("usage: kek rewrap", output, StringComparison.Ordinal);
        Assert.Equal(0, database.Opens);
    }

    [Fact]
    public async Task A_refusal_from_the_database_port_is_one_safe_line_and_exit_1()
    {
        var (exit, output, database) = await CommandHarness.RunAsync(new KekRewrapCommand(), Ct, "rewrap", "--from", "file");

        Assert.Equal(1, exit);
        Assert.Equal(1, database.Opens);
        Assert.Contains("KEK re-wrap refused: database refused for the test", output, StringComparison.Ordinal);
    }

    [Fact]
    public void The_manifest_provides_the_host_subcommand_role()
    {
        Assert.Equal("kek", new KekRewrapCommand().Name);
        Assert.Contains("host:subcommand:kek", KekRewrapCommand.ManifestDefinition.Provides);
    }

    [Fact]
    public void Only_components_that_provide_a_kek_kind_contribute_registrations()
    {
        ICdaxModule[] components = [new DpapiKekComponent(), new Bazaar.Server.Identity.Kek.Tpm.TpmKekComponent(), new Bazaar.Server.Identity.Kek.OpenBao.OpenBaoKekComponent(), new KekRewrapCommand()];

        var names = CommandSupport.KekRegistrations(components, new ConfigurationBuilder().Build()).Select(r => r.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(["dpapi", "openbao", "tpm"], names);
    }

    [Fact]
    public void With_no_kek_components_loaded_there_are_no_registrations()
    {
        Assert.Empty(CommandSupport.KekRegistrations([new KekRewrapCommand()], new ConfigurationBuilder().Build()));
    }
}
