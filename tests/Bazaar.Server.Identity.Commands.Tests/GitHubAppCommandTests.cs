namespace Bazaar.Server.Identity.Commands.Tests;

/// <summary>The operator's <c>github-app import</c> command refuses bad input before it touches a database or a key (doc 14 "One secret store").</summary>
public sealed class GitHubAppCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-github-app-" + Guid.NewGuid().ToString("N"));

    public GitHubAppCommandTests() => Directory.CreateDirectory(_root);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [InlineData]
    [InlineData("export")]
    [InlineData("import", "--agent", "a")]
    [InlineData("import", "--agent", "a", "--app-id", "12")]
    public async Task Missing_or_unknown_arguments_print_the_usage_and_exit_1(params string[] args)
    {
        var (exit, output, database) = await CommandHarness.RunAsync(new GitHubAppCommand(), Ct, args);

        Assert.Equal(1, exit);
        Assert.Contains("usage: github-app import", output, StringComparison.Ordinal);
        Assert.Equal(0, database.Opens);
    }

    [Fact]
    public async Task A_key_file_that_is_not_a_pem_is_refused_before_the_database_is_opened_and_is_not_echoed()
    {
        var file = Path.Combine(_root, "key.pem");
        await File.WriteAllTextAsync(file, "not-a-private-key-secret-text", Ct);

        var (exit, output, database) = await CommandHarness.RunAsync(new GitHubAppCommand(), Ct, "import", "--agent", "a", "--app-id", "12", "--key-file", file);

        Assert.Equal(1, exit);
        Assert.Equal(0, database.Opens);
        Assert.Contains("refused", output, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-text", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_key_file_is_refused()
    {
        var (exit, output, _) = await CommandHarness.RunAsync(new GitHubAppCommand(), Ct, "import", "--agent", "a", "--app-id", "12", "--key-file", Path.Combine(_root, "absent"));

        Assert.Equal(1, exit);
        Assert.Contains("refused", output, StringComparison.Ordinal);
    }

    [Fact]
    public void The_manifest_provides_the_host_subcommand_role()
    {
        Assert.Equal("github-app", new GitHubAppCommand().Name);
        Assert.Contains("host:subcommand:github-app", GitHubAppCommand.ManifestDefinition.Provides);
    }
}
