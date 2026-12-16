namespace Bazaar.Server.Identity.Commands.Tests;

/// <summary>The operator's <c>gitlab-token import</c> command refuses bad input before it touches a database or a key (doc 14 "GitLab access tokens" [PROPOSED]).</summary>
public sealed class GitLabTokenCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-gitlab-token-" + Guid.NewGuid().ToString("N"));

    public GitLabTokenCommandTests() => Directory.CreateDirectory(_root);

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

    private static async Task<(int Exit, string Output)> RunAsync(params string[] args)
    {
        var (exit, output, _) = await CommandHarness.RunAsync(new GitLabTokenCommand(), Ct, args);
        return (exit, output);
    }

    [Theory]
    [InlineData]
    [InlineData("export")]
    [InlineData("import", "--agent", "agent-1")]
    [InlineData("import", "--token-file", "x")]
    public async Task Missing_or_unknown_arguments_print_the_usage_and_exit_1(params string[] args)
    {
        var (exit, output) = await RunAsync(args);

        Assert.Equal(1, exit);
        Assert.Contains("usage: gitlab-token import", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_expiry_that_is_not_a_time_is_refused()
    {
        var (exit, output) = await RunAsync("import", "--agent", "agent-1", "--token-file", Path.Combine(_root, "t"), "--expires", "next tuesday-ish");

        Assert.Equal(1, exit);
        Assert.Contains("--expires", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_file_with_more_than_one_line_or_none_is_refused_and_the_token_is_not_echoed()
    {
        var multi = Path.Combine(_root, "multi");
        await File.WriteAllTextAsync(multi, "glpat-first-line\nglpat-second-line\n", Ct);
        var empty = Path.Combine(_root, "empty");
        await File.WriteAllTextAsync(empty, "  \n", Ct);

        var (exitMulti, outputMulti) = await RunAsync("import", "--agent", "agent-1", "--token-file", multi);
        var (exitEmpty, _) = await RunAsync("import", "--agent", "agent-1", "--token-file", empty);

        Assert.Equal(1, exitMulti);
        Assert.Equal(1, exitEmpty);
        Assert.DoesNotContain("glpat", outputMulti, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_token_file_is_refused()
    {
        var (exit, output) = await RunAsync("import", "--agent", "agent-1", "--token-file", Path.Combine(_root, "absent"));

        Assert.Equal(1, exit);
        Assert.Contains("refused", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_good_token_file_reaches_the_database_port_and_a_refusal_there_is_one_safe_line()
    {
        var file = Path.Combine(_root, "good");
        await File.WriteAllTextAsync(file, "glpat-good-token\n", Ct);

        var (exit, output, database) = await CommandHarness.RunAsync(new GitLabTokenCommand(), Ct, "import", "--agent", "agent-1", "--token-file", file);

        Assert.Equal(1, exit);
        Assert.Equal(1, database.Opens);
        Assert.Contains("database refused for the test", output, StringComparison.Ordinal);
        Assert.DoesNotContain("glpat", output, StringComparison.Ordinal);
    }

    [Fact]
    public void The_manifest_provides_the_host_subcommand_role_and_describes_itself()
    {
        var manifest = GitLabTokenCommand.ManifestDefinition;

        Assert.Equal("gitlab-token", new GitLabTokenCommand().Name);
        Assert.Contains("host:subcommand:gitlab-token", manifest.Provides);
        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
        Assert.NotEmpty(manifest.Tags ?? []);
    }
}
