using Bazaar.Contracts.Gc;
using Bazaar.Degradation;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.TimeMachine;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.WhatIf.Host.Tests;

public sealed class WhatIfHostTests
{
    private static readonly Guid _owner = Guid.Parse("11111111-1111-7111-8111-111111111111");

    private sealed class FakeForks(Func<ForkRequest, Guid> newGc) : IForkService
    {
        public List<ForkRequest> Requests { get; } = [];

        public Task<ForkResult> ForkAsync(ForkRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            var link = new ForkLink(newGc(request), request.SourceGcId, request.SourceSeq, "abc123", request.RequestId, DateTimeOffset.UnixEpoch);
            return Task.FromResult(new ForkResult(link, true));
        }
    }

    private sealed class FakeOwner(Guid? id) : IFirstRunOwner
    {
        public Task<Guid?> GetOwnerPrincipalIdAsync(CancellationToken cancellationToken = default) => Task.FromResult(id);
    }

    private sealed class FakeWriter : IGcLogWriter
    {
        public List<AppendRequest> Appended { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Appended.Add(request);
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Fork_is_requested_as_the_owner_and_maps_to_a_separate_sandbox_gc()
    {
        var source = Guid.NewGuid();
        var sandbox = Guid.NewGuid();
        var forks = new FakeForks(_ => sandbox);
        var fork = await new TimeMachineForkSource(forks, new FakeOwner(_owner)).ForkAsync(source, 42, TestContext.Current.CancellationToken);

        Assert.Equal(sandbox, fork.SandboxGcId);
        Assert.Equal(source, fork.SourceGcId);
        Assert.Equal(42, fork.SourceSeq);
        Assert.Equal("abc123", fork.VaultCommit);
        var request = Assert.Single(forks.Requests);
        Assert.Equal(PrincipalKind.Owner, request.Requester.Kind);
        Assert.Equal(_owner, request.Requester.Id);
    }

    [Fact]
    public async Task Fork_boundary_refuses_a_fork_that_is_the_live_gc()
    {
        var source = Guid.NewGuid();
        var source2 = new TimeMachineForkSource(new FakeForks(r => r.SourceGcId), new FakeOwner(_owner));
        await Assert.ThrowsAsync<InvalidOperationException>(() => source2.ForkAsync(source, 1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Fork_without_an_owner_is_refused_before_any_fork()
    {
        var forks = new FakeForks(_ => Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidOperationException>(() => new TimeMachineForkSource(forks, new FakeOwner(null)).ForkAsync(Guid.NewGuid(), 1, TestContext.Current.CancellationToken));
        Assert.Empty(forks.Requests);
    }

    [Fact]
    public async Task Report_is_one_system_entry_with_a_stable_message_id()
    {
        var writer = new FakeWriter();
        var gc = Guid.NewGuid();
        var sink = new GcWhatIfReportSink(writer);
        await Assert.ThrowsAsync<NotSupportedException>(() => sink.PostSystemEntryAsync(gc, "report \"one\"", TestContext.Current.CancellationToken)); // the fake returns no result; only the request matters
        await Assert.ThrowsAsync<NotSupportedException>(() => sink.PostSystemEntryAsync(gc, "report \"one\"", TestContext.Current.CancellationToken));

        Assert.Equal(2, writer.Appended.Count);
        var first = writer.Appended[0];
        Assert.Equal(GcEventKinds.System, first.Kind);
        Assert.Equal(AuthorKind.System, first.AuthorKind);
        Assert.Equal(gc, first.GcId);
        Assert.Equal(first.ClientMsgId, writer.Appended[1].ClientMsgId);
        using var doc = System.Text.Json.JsonDocument.Parse(first.PayloadJson!);
        Assert.Equal("what_if_report", doc.RootElement.GetProperty("kind").GetString());
        Assert.Equal("report \"one\"", doc.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Missing_modules_degrade_instead_of_throwing()
    {
        var services = new ServiceCollection();
        services.AddBazaarWhatIf();
        services.AddBazaarWhatIfHost();
        await using var sp = services.BuildServiceProvider();

        var fork = await Assert.ThrowsAsync<PartUnavailableException>(() => sp.GetRequiredService<IWhatIfForkSource>().ForkAsync(Guid.NewGuid(), 1, TestContext.Current.CancellationToken));
        Assert.Contains("IForkService", fork.Part.Missing);
        await Assert.ThrowsAsync<PartUnavailableException>(() => sp.GetRequiredService<IWhatIfReportSink>().PostSystemEntryAsync(Guid.NewGuid(), "x", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Present_modules_bind_the_real_ports()
    {
        var services = new ServiceCollection();
        services.AddBazaarWhatIf();
        services.AddSingleton<IForkService>(new FakeForks(_ => Guid.NewGuid()));
        services.AddSingleton<IFirstRunOwner>(new FakeOwner(_owner));
        services.AddSingleton<IGcLogWriter>(new FakeWriter());
        services.AddBazaarWhatIfHost();
        using var sp = services.BuildServiceProvider();

        Assert.IsType<TimeMachineForkSource>(sp.GetRequiredService<IWhatIfForkSource>());
        Assert.IsType<GcWhatIfReportSink>(sp.GetRequiredService<IWhatIfReportSink>());
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("2")]
    [InlineData("-0.1")]
    public void A_bad_weight_degrades_to_zero_and_reports_without_throwing(string value)
    {
        var parts = new Parts();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [WhatIfComponent.ReputationWeightConfigKey] = value }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IDegradedParts>(parts);
        services.AddBazaarWhatIf(config);
        using var sp = services.BuildServiceProvider();

        Assert.Equal(0m, sp.GetRequiredService<WhatIfSettings>().ReputationWeight);
        Assert.Contains(parts.Reported, p => p.Part == "settings");
    }

    [Fact]
    public void A_good_weight_is_kept()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [WhatIfComponent.ReputationWeightConfigKey] = "0.25" }).Build();
        var services = new ServiceCollection();
        services.AddBazaarWhatIf(config);
        using var sp = services.BuildServiceProvider();
        Assert.Equal(0.25m, sp.GetRequiredService<WhatIfSettings>().ReputationWeight);
    }

    private sealed class Parts : IDegradedParts
    {
        public List<(string Module, string Part)> Reported { get; } = [];

        public void Report(string moduleId, string part, IReadOnlyList<string> missing) => Reported.Add((moduleId, part));

        public IReadOnlyList<DegradedPart> Snapshot() => [];
    }
}
