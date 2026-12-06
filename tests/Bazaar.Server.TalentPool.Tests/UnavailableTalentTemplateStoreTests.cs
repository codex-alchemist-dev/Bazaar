using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.TalentPool.Tests;

/// <summary>With no database the template store is a refusing stand-in and health names the missing database (owner, 2026-12-06).</summary>
public sealed class UnavailableTalentTemplateStoreTests
{
    [Fact]
    public async Task The_default_registration_is_the_unavailable_store_and_reports_the_missing_database()
    {
        var parts = new RecordingParts();
        var services = new ServiceCollection();
        services.AddSingleton<IDegradedParts>(parts);
        services.AddBazaarTalentPool();

        using var provider = services.BuildServiceProvider();
        var store = Assert.IsType<UnavailableTalentTemplateStore>(provider.GetRequiredService<ITalentTemplateStore>());
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal("talent-pool:template-store", store.Part.Name);
        Assert.Empty(await store.ListLatestAsync(ct));
        Assert.Empty(await store.ListVersionsAsync("reviewer", ct));
        Assert.Null(await store.FindAsync("reviewer", null, ct));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.AddAsync(null!, ct));
        Assert.Contains("database", Assert.Single(parts.Snapshot()).Reason);
    }

    private sealed class RecordingParts : IDegradedParts
    {
        private readonly List<DegradedPart> _parts = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => _parts.Add(new DegradedPart(moduleId, part, missing));

        public IReadOnlyList<DegradedPart> Snapshot() => _parts;
    }
}
