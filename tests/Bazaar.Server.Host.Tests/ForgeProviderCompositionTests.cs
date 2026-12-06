using Bazaar.Server.Git;
using Bazaar.Server.Git.GitHub;
using Bazaar.Server.Git.GitLab;
using Bazaar.Server.Host.Composition;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>The forge providers in the host (doc 52, "Forges"): the GitHub and GitLab providers compose into <see cref="IForgeRegistry"/>.</summary>
public sealed class ForgeProviderCompositionTests : IDisposable
{
    private const string _dbEnv = "BAZAAR_HOST_FORGE_TEST_DB";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-host-forge-" + Guid.NewGuid().ToString("N"));

    public ForgeProviderCompositionTests() => Environment.SetEnvironmentVariable(_dbEnv, "Host=localhost;Database=unused");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_dbEnv, null);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Composes the host. <paramref name="bindCredentials"/> runs first, so a test's source wins over any default (TryAdd).</summary>
    private ServiceProvider Compose(Action<IServiceCollection>? bindCredentials = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
            ["Bazaar:Host:DataRoot"] = Path.Combine(_root, "data"),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _dbEnv,
        });
        bindCredentials?.Invoke(builder.Services);
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        builder.Services.ReplaceKekProviderWithTestKek();
        return builder.Services.BuildServiceProvider();
    }

    [Fact]
    public void The_registry_resolves_github_and_gitlab_with_a_host_bound_credential_source()
    {
        var provider = Compose(services => services.AddSingleton<IGitCredentialSource>(new FakeCredentialSource()));

        var registry = provider.GetRequiredService<IForgeRegistry>();

        Assert.Contains("github", registry.ProviderIds, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("gitlab", registry.ProviderIds, StringComparer.OrdinalIgnoreCase);
        Assert.IsType<GitHubForgeProvider>(registry.Resolve("github"));
        Assert.IsType<GitLabForgeProvider>(registry.Resolve("gitlab"));
        Assert.IsType<GitHubMergeExecutor>(registry.ResolveMergeExecutor("github"));
        Assert.IsType<GitLabMergeExecutor>(registry.ResolveMergeExecutor("gitlab"));
    }

    [Fact]
    public void Without_any_bound_credential_source_both_providers_still_compose()
    {
        // The coding harness is off by default and binds no credential source. The providers must still resolve (they fail closed at
        // the lease, not at construction), so the registry and the merge gate do not break a default host.
        var provider = Compose();

        var registry = provider.GetRequiredService<IForgeRegistry>();

        Assert.Contains("github", registry.ProviderIds, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("gitlab", registry.ProviderIds, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_git_module_starts_before_both_forge_providers()
    {
        var order = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();

        Assert.Contains("git", order);
        Assert.Contains("git-github", order);
        Assert.Contains("git-gitlab", order);
        Assert.True(order.IndexOf("git") < order.IndexOf("git-github"));
        Assert.True(order.IndexOf("git") < order.IndexOf("git-gitlab"));
    }

    private sealed class FakeCredentialSource : IGitCredentialSource
    {
        public Task<GitCredential> LeaseAsync(RepoRef repo, GitOperation operation, CancellationToken cancellationToken) =>
            Task.FromResult(new GitCredential("x-access-token", "fake-token", DateTimeOffset.UtcNow.AddHours(1)));
    }
}
