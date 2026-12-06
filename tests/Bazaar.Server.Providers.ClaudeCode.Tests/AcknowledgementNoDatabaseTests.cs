using Bazaar.Degradation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Bazaar.Server.Providers.ClaudeCode.Tests;

/// <summary>With no durable settings store the acknowledgement store is fail-closed, not in-memory (owner, 2026-12-06; doc 91 T6, T10).</summary>
public sealed class AcknowledgementNoDatabaseTests
{
    private sealed class Parts : IDegradedParts
    {
        public List<string> Names { get; } = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => Names.Add(moduleId + ":" + part);

        public IReadOnlyList<DegradedPart> Snapshot() => [];
    }

    [Fact]
    public async Task Default_store_reads_as_not_accepted_refuses_to_record_and_setup_stops_with_a_reason()
    {
        var parts = new Parts();
        var services = new ServiceCollection();
        services.AddSingleton<IDegradedParts>(parts);
        new ClaudeCodeComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        var ct = TestContext.Current.CancellationToken;

        var store = Assert.IsType<UnavailableClaudeCodeAcknowledgementStore>(sp.GetRequiredService<IClaudeCodeAcknowledgementStore>());
        Assert.Null(await store.GetAcknowledgedAtAsync(ct));
        await Assert.ThrowsAsync<PartUnavailableException>(async () => await store.RecordAsync(DateTimeOffset.UnixEpoch, ct));
        Assert.Contains("claude-code-cli:acknowledgement-store", parts.Names);

        var report = await sp.GetRequiredService<ClaudeCodeGuidedSetup>().RunAsync(new ClaudeCodeSetupRequest { AcceptedTerms = true }, ct);
        Assert.False(report.Ready);
        var failed = Assert.Single(report.Steps, s => s.Status == ClaudeCodeStepStatus.Failed);
        Assert.Equal(ClaudeCodeSetupStep.Terms, failed.Step);
    }
}
