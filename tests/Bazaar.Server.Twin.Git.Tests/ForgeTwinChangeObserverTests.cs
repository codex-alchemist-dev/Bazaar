using Bazaar.Server.Git;
using Bazaar.Server.Twin;
using Bazaar.Server.Twin.Git;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Twin.Git.Tests;

public sealed class ForgeTwinChangeObserverTests
{
    private sealed class Signal : ITwinChangeSignal
    {
        public List<(string Project, TwinChangeKind Kind)> Calls { get; } = [];

        public bool Throws { get; init; }

        public Task NotifyAsync(string projectId, TwinChangeKind kind, CancellationToken ct)
        {
            if (Throws)
            {
                throw new InvalidOperationException("signal down");
            }

            Calls.Add((projectId, kind));
            return Task.CompletedTask;
        }
    }

    private static TwinProjectRepos Repos() => new([new("alpha", "Acme/Alpha")]);

    private static ForgeChange Change(string repo, ForgeChangeKind kind) => new("github", repo, kind, DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData(ForgeChangeKind.PullRequestMerged, TwinChangeKind.PullRequestMerged)]
    [InlineData(ForgeChangeKind.CiCompleted, TwinChangeKind.CiCompleted)]
    [InlineData(ForgeChangeKind.TagCreated, TwinChangeKind.TagCreated)]
    public async Task A_change_in_a_mapped_repo_signals_its_project_with_the_matching_kind(ForgeChangeKind forge, TwinChangeKind twin)
    {
        var signal = new Signal();
        await new ForgeTwinChangeObserver(Repos(), () => signal).OnForgeChangeAsync(Change("acme/alpha", forge), CancellationToken.None);

        Assert.Equal([("alpha", twin)], signal.Calls);
    }

    [Fact]
    public async Task An_unmapped_repo_or_a_missing_twin_signals_nothing_and_a_failing_signal_is_quiet()
    {
        var signal = new Signal();
        await new ForgeTwinChangeObserver(Repos(), () => signal).OnForgeChangeAsync(Change("acme/other", ForgeChangeKind.PullRequestMerged), CancellationToken.None);
        await new ForgeTwinChangeObserver(Repos(), () => null).OnForgeChangeAsync(Change("acme/alpha", ForgeChangeKind.PullRequestMerged), CancellationToken.None);
        await new ForgeTwinChangeObserver(Repos(), () => new Signal { Throws = true }).OnForgeChangeAsync(Change("acme/alpha", ForgeChangeKind.CiCompleted), CancellationToken.None);

        Assert.Empty(signal.Calls);
    }

    [Fact]
    public void The_map_is_read_from_the_operator_setting_and_is_empty_by_default()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Bazaar:Twin:ProjectRepos:alpha"] = " Acme/Alpha ",
            ["Bazaar:Twin:ProjectRepos:blank"] = "  ",
        }).Build();

        var repos = TwinProjectRepos.From(config);

        Assert.Equal("alpha", repos.SlugOf("ACME/ALPHA"));
        Assert.Equal("Acme/Alpha", repos.RepoOf("alpha"));
        Assert.Null(repos.RepoOf("blank"));
        Assert.True(TwinProjectRepos.From(new ConfigurationBuilder().Build()).IsEmpty);
    }
}

public sealed class TwinGitComponentTests
{
    [Fact]
    public void The_component_registers_the_observer_and_the_three_twin_source_ports()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new TwinGitComponent().AddServices(services, new ConfigurationBuilder().Build());

        foreach (var port in new[] { typeof(IForgeChangeObserver), typeof(ITwinRepoFileSource), typeof(ITwinPullRequestEventSource), typeof(ITwinCiRunSource) })
        {
            Assert.Contains(services, d => d.ServiceType == port);
        }
    }

    [Fact]
    public async Task Without_the_git_module_the_sources_resolve_and_answer_nothing()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new TwinGitComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);

        var files = (ITwinRepoFileSource)provider.GetService(typeof(ITwinRepoFileSource))!;
        var prs = (ITwinPullRequestEventSource)provider.GetService(typeof(ITwinPullRequestEventSource))!;
        Assert.Null(await files.ReadAsync("alpha", "x", TestContext.Current.CancellationToken));
        Assert.Empty(await prs.ListAsync("alpha", TestContext.Current.CancellationToken));
    }
}
