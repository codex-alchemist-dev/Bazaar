using System.Data.Common;
using Bazaar.Host.Subcommands;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.DeviceEnrolment.Postgres.Tests;

/// <summary>The <c>enrol-code</c> host subcommand a device enrolment component contributes (BAZAAR-COMPONENTS section 3.3).</summary>
public sealed class EnrolCodeSubcommandTests
{
    private sealed class RefusingDatabase : IHostSubcommandDatabase
    {
        public int Opens { get; private set; }

        public Task<DbDataSource> OpenCurrentAsync(CancellationToken ct)
        {
            Opens++;
            throw new HostSubcommandRefusedException("database refused for the test");
        }

        public Task<string> ResolveConnectionStringAsync(CancellationToken ct) => throw new HostSubcommandRefusedException("no");
    }

    private static async Task<(int Exit, string Text, RefusingDatabase Database)> RunAsync(params string[] args)
    {
        var writer = new StringWriter();
        var database = new RefusingDatabase();
        var exit = await new EnrolCodeSubcommand().RunAsync(new HostSubcommandContext(writer, new ConfigurationBuilder().Build(), database), args, TestContext.Current.CancellationToken);
        return (exit, writer.ToString(), database);
    }

    [Fact]
    public async Task An_argument_prints_the_usage_and_does_not_open_the_database()
    {
        var (exit, text, database) = await RunAsync("extra");

        Assert.Equal(1, exit);
        Assert.Contains("usage: enrol-code", text, StringComparison.Ordinal);
        Assert.Equal(0, database.Opens);
    }

    [Fact]
    public async Task A_refusal_from_the_database_port_is_one_safe_line_and_no_code()
    {
        var (exit, text, database) = await RunAsync();

        Assert.Equal(1, exit);
        Assert.Equal(1, database.Opens);
        Assert.StartsWith("Enrolment code not issued: database refused for the test", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_manifest_provides_the_host_subcommand_role()
    {
        Assert.Equal("enrol-code", new EnrolCodeSubcommand().Name);
        Assert.Contains("host:subcommand:enrol-code", EnrolCodeSubcommand.ManifestDefinition.Provides);
        Assert.Contains("device-enrolment", EnrolCodeSubcommand.ManifestDefinition.DependsOn);
    }
}
