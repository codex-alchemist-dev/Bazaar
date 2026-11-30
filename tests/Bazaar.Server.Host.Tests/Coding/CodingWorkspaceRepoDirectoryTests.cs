using Bazaar.Server.CodingGit.GitHub;
using Bazaar.Server.CodingPermissions.Git;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.CodingWorkspace;
using Bazaar.Server.Git;
using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.Host.Composition;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests.Coding;

public class CodingWorkspaceRepoDirectoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Clone(string name) => Path.Combine(Path.GetTempPath(), "bazaar-clones", name);

    private static CodingRepoOptions Repo(string id, long installation = 4242, long repository = 9001, string? clone = null) => new()
    {
        Id = id,
        Owner = "acme",
        Name = "widgets",
        ClonePath = clone ?? Clone(id),
        InstallationId = installation,
        RepositoryId = repository,
    };

    [Fact]
    public async Task The_directory_lists_each_complete_operator_repo_as_a_github_binding()
    {
        var options = new CodingWorkspaceOptions();
        options.Repos.Add(Repo("widgets"));
        var directory = new CodingWorkspaceRepoDirectory(options);

        var info = await directory.FindAsync("WIDGETS", Ct);

        Assert.NotNull(info);
        Assert.Equal(new RepoRef("github", "acme/widgets"), info.Repo);
        Assert.Equal("4242", info.InstallationId);
        Assert.Equal("9001", info.ProviderRepositoryId);
        Assert.Equal(Clone("widgets"), info.LocalClonePath);
    }

    [Fact]
    public async Task Incomplete_or_relative_entries_are_left_out_so_they_fail_closed()
    {
        var options = new CodingWorkspaceOptions();
        options.Repos.Add(Repo("no-install", installation: 0));
        options.Repos.Add(Repo("no-repo-id", repository: 0));
        options.Repos.Add(Repo("relative", clone: "relative/path"));
        options.Repos.Add(Repo("good"));
        var directory = new CodingWorkspaceRepoDirectory(options);

        var all = await directory.ListAsync(Ct);

        Assert.Equal(["good"], all.Select(r => r.RepositoryId));
    }

    [Fact]
    public async Task The_host_composition_resolves_the_credential_source_and_the_repo_directory_for_the_configured_repos()
    {
        // The coding source only offers a repo whose local clone exists, so the test creates the clone directory.
        Directory.CreateDirectory(Clone("widgets"));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Coding:Harness:Enabled"] = "true",
                ["Coding:Harness:Git:AppNoreplyEmail"] = "bot@noreply.example.test",
                ["Coding:Harness:Repo"] = "widgets",
                ["Coding:Workspace:Root"] = Path.Combine(Path.GetTempPath(), "bazaar-agents"),
                ["Coding:Workspace:Repos:0:Id"] = "widgets",
                ["Coding:Workspace:Repos:0:Owner"] = "acme",
                ["Coding:Workspace:Repos:0:Name"] = "widgets",
                ["Coding:Workspace:Repos:0:ClonePath"] = Clone("widgets"),
                ["Coding:Workspace:Repos:0:InstallationId"] = "4242",
                ["Coding:Workspace:Repos:0:RepositoryId"] = "9001",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IGitHubTokenProvider>(new NoTokens());
        services.AddBazaarCodingHarness(configuration);
        using var provider = services.BuildServiceProvider();

        var directory = provider.GetRequiredService<IGitRepositoryDirectory>();
        var configured = Assert.Single(await directory.ListAsync(Ct));
        Assert.Equal("widgets", configured.RepositoryId);
        Assert.IsType<GitHubRepoCredentialSource>(provider.GetRequiredService<IGitCredentialSource>());
        var repo = await provider.GetRequiredService<ICodingRepoSource>().FindAsync("widgets", Ct);
        Assert.Equal(9001, repo?.RepositoryId);
    }

    private sealed class NoTokens : IGitHubTokenProvider
    {
        public Task<GitHubToken> GetTokenAsync(GitHubTokenScope scope, CancellationToken cancellationToken) =>
            Task.FromResult(new GitHubToken("unused", DateTimeOffset.UtcNow.AddMinutes(5)));
    }
}
