using System.Text;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.Setup.Coding;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Coding.GuestHost.Tests;

/// <summary>What the coding setup step writes must be what <c>run_checks</c> reads: one Build, one Test, no malformed entry.</summary>
public sealed class SetupCheckDefaultsTests
{
    private static GuestCheckOptions Read(string checks)
    {
        var json = CodingHostConfig.Render(true, "acme/app", "app@users.noreply.example", checks);
        var configuration = new ConfigurationBuilder().AddJsonStream(new MemoryStream(json)).Build();
        return GuestCheckOptions.From(configuration);
    }

    [Fact]
    public void The_dotnet_default_has_exactly_one_build_and_a_test_command()
    {
        var options = Read(CodingSetupContract.DotnetChecks);

        Assert.Equal(1, options.Commands.Count(c => c.Kind == CheckToolKind.Build));
        Assert.Equal(1, options.Commands.Count(c => c.Kind == CheckToolKind.Test));
        Assert.Contains(options.Commands, c => c.Kind == CheckToolKind.Other && c.Argv.SequenceEqual(["dotnet", "format", "--verify-no-changes"]));
        Assert.All(options.Commands, c => Assert.True(c.Timeout is { } t && t > TimeSpan.Zero));
    }

    [Fact]
    public void No_checks_leaves_nothing_to_run()
    {
        Assert.Empty(Read(CodingSetupContract.NoChecks).Commands);
    }
}
