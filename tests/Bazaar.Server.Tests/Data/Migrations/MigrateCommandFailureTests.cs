using Bazaar.Server.Data.Migrations;
using Cdax.Database;

namespace Bazaar.Server.Tests.Data.Migrations;

/// <summary>migrate reports a database that cannot be reached or a bad connection string as one safe line and exit code 1, never an exception. No database needed.</summary>
public sealed class MigrateCommandFailureTests
{
    private static async Task<(int Code, string Output)> RunAsync(string connectionString)
    {
        using var output = new StringWriter();
        var code = await MigrateCommand.RunAsync(connectionString, new InMemoryMigrationSource([]), "linux", output, ct: TestContext.Current.CancellationToken);
        return (code, output.ToString());
    }

    [Fact]
    public async Task An_unreachable_database_is_one_refusal_line_without_the_password()
    {
        var (code, output) = await RunAsync("Host=127.0.0.1;Port=1;Username=bazaar;Password=hunter2;Database=bazaar;Timeout=2;Command Timeout=2");

        Assert.Equal(1, code);
        Assert.StartsWith("migrate refused: ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", output, StringComparison.Ordinal);
        Assert.Single(output.TrimEnd().Split('\n'));
    }

    [Fact]
    public async Task A_malformed_connection_string_is_a_refusal_not_an_exception()
    {
        var (code, output) = await RunAsync("this is not a connection string");

        Assert.Equal(1, code);
        Assert.Contains("migrate refused: ", output, StringComparison.Ordinal);
    }
}
