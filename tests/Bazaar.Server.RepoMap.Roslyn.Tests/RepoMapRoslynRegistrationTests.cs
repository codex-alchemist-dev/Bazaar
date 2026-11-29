using Bazaar.Server.RepoMap;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.RepoMap.Roslyn.Tests;

public sealed class RepoMapRoslynRegistrationTests
{
    [Fact]
    public void AddBazaarRepoMapRoslyn_registers_the_C_sharp_extractor()
    {
        var services = new ServiceCollection();
        services.AddBazaarRepoMapRoslyn();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<RoslynCSharpSymbolExtractor>(Assert.Single(provider.GetServices<ISymbolExtractor>()));
    }

    [Fact]
    public void AddBazaarRepoMapRoslyn_keeps_an_extractor_that_was_added_first()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISymbolExtractor, NoopExtractor>();
        services.AddBazaarRepoMapRoslyn();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<NoopExtractor>(Assert.Single(provider.GetServices<ISymbolExtractor>()));
    }

    private sealed class NoopExtractor : ISymbolExtractor
    {
        public bool Supports(string path) => false;

        public Task<IReadOnlyList<CodeSymbol>> ExtractAsync(string path, string content, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<CodeSymbol>>([]);
    }
}
