using System.Data.Common;
using Bazaar.Host.Subcommands;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Identity.Commands.Tests;

/// <summary>A database port that refuses with one safe line, as the host's does for a bad option set, so a command never reaches a store.</summary>
internal sealed class RefusingDatabase(string line = "database refused for the test") : IHostSubcommandDatabase
{
    public int Opens { get; private set; }

    public Task<DbDataSource> OpenCurrentAsync(CancellationToken ct)
    {
        Opens++;
        throw new HostSubcommandRefusedException(line);
    }

    public Task<string> ResolveConnectionStringAsync(CancellationToken ct) => throw new HostSubcommandRefusedException(line);
}

internal static class CommandHarness
{
    public static async Task<(int Exit, string Output, RefusingDatabase Database)> RunAsync(IHostSubcommand command, CancellationToken ct, params string[] args)
    {
        using var output = new StringWriter();
        var database = new RefusingDatabase();
        var context = new HostSubcommandContext(output, new ConfigurationBuilder().Build(), database, [(ICdaxModule)command]);
        var exit = await command.RunAsync(context, args, ct);
        return (exit, output.ToString(), database);
    }
}
