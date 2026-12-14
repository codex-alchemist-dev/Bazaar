using Bazaar.Server.Host.Startup;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The feature operator commands that moved out of the host (BAZAAR-COMPONENTS section 3.3, M8): the distribution list still serves them under the same
/// names, and a component that is switched off answers <c>module not installed</c> with a non-zero exit instead of crashing.
/// </summary>
public sealed class HostSubcommandDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, string, string> Moved => new()
    {
        { "github-app", "identity-command-github-app", "usage: github-app import" },
        { "gitlab-token", "identity-command-gitlab-token", "usage: gitlab-token import" },
        { "kek", "identity-command-kek", "usage: kek rewrap" },
        { "enrol-code", "device-enrolment-command", "usage: enrol-code" },
    };

    private static async Task<(int? Exit, string Output)> RunAsync(IConfiguration configuration, params string[] args)
    {
        using var output = new StringWriter();
        var exit = await HostSubcommands.TryRunAsync(args, output, configuration, Ct);
        return (exit, output.ToString());
    }

    [Theory]
    [MemberData(nameof(Moved))]
    public async Task A_moved_command_is_found_through_the_distribution_list(string name, string componentId, string usage)
    {
        _ = componentId;
        var args = name == "enrol-code" ? new[] { name, "extra" } : [name];

        var (exit, output) = await RunAsync(new ConfigurationBuilder().Build(), args);

        Assert.Equal(1, exit);
        Assert.Contains(usage, output, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Moved))]
    public async Task A_switched_off_component_answers_module_not_installed_and_exits_non_zero(string name, string componentId, string usage)
    {
        _ = usage;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Cdax:Modules:" + componentId + ":Enabled"] = "false" })
            .Build();

        var (exit, output) = await RunAsync(configuration, name, "import");

        Assert.Equal(1, exit);
        Assert.Contains("module not installed", output, StringComparison.Ordinal);
        Assert.Contains(componentId, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_name_is_not_a_subcommand_so_the_host_starts_normally()
    {
        var (exit, _) = await RunAsync(new ConfigurationBuilder().Build(), "not-a-command");

        Assert.Null(exit);
    }
}
