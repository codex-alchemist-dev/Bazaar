using Bazaar.Contracts.Gc;
using Bazaar.LoopGuard.Abstractions;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Sanitization;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.LoopGuard;
using Bazaar.Server.PsychWard.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.PsychWard.Tests;

/// <summary>A loop-guard trip, through the real recorder and the real gate, ends as a ward stay (doc 26, section 1).</summary>
public class LoopTripToWardTests
{
    private static readonly Guid _a = Guid.Parse("00000000-0000-7000-8000-00000000000a");
    private static readonly Guid _b = Guid.Parse("00000000-0000-7000-8000-00000000000b");

    private sealed class FakeGuardEvents : IGuardEventStore
    {
        public List<(Guid GcId, string Kind, string Counters)> Rows { get; } = [];

        public Task RecordAsync(Guid gcId, string kind, string countersJson, CancellationToken cancellationToken)
        {
            Rows.Add((gcId, kind, countersJson));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeWriter : IGcLogWriter
    {
        public List<AppendRequest> Appended { get; } = [];

        public Task<AppendResult> AppendAsync(AppendRequest request, CancellationToken ct)
        {
            Appended.Add(request);
            return Task.FromResult(new AppendResult(request.GcId, Appended.Count, Guid.NewGuid(), false, DateTimeOffset.UnixEpoch));
        }

        public async Task<IReadOnlyList<AppendResult>> AppendManyAsync(IReadOnlyList<AppendRequest> requests, CancellationToken ct)
        {
            var results = new List<AppendResult>();
            foreach (var r in requests)
            {
                results.Add(await AppendAsync(r, ct));
            }

            return results;
        }
    }

    private sealed class FakeSanitizer : ITextSanitizer
    {
        public SanitizedText Sanitize(string text, SensitiveTerms terms) => new(text, []);
    }

    private static ServiceProvider Host(bool withWard, FakeGuardEvents events, FakeWriter writer, PsychWardSettings? settings = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        services.AddSingleton<ITextSanitizer, FakeSanitizer>();
        services.AddSingleton<IGuardEventStore>(events);
        services.AddSingleton<IGcLogWriter>(writer);
        if (settings is not null)
        {
            services.AddSingleton(settings);
        }

        if (withWard)
        {
            services.AddInMemoryWardStores();
            services.AddBazaarPsychWard();
        }

        services.AddBazaarLoopTripHandling();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task A_trip_through_the_recorder_admits_every_agent_to_the_ward()
    {
        var events = new FakeGuardEvents();
        var writer = new FakeWriter();
        using var sp = Host(true, events, writer);
        var trip = new LoopTrip(Guid.NewGuid(), "ping_pong", "too many bounces", [_a, _b]);

        await sp.GetRequiredService<ILoopTripHandler>().HandleAsync(trip, CancellationToken.None);

        var overview = await sp.GetRequiredService<IPsychWardService>().GetOverviewAsync(CancellationToken.None);
        Assert.Equal(2, overview.ActiveStays.Count);
        Assert.All(overview.ActiveStays, s => Assert.Equal(WardTrigger.LoopGuard, s.Trigger));
        Assert.Single(events.Rows);
        Assert.Contains(writer.Appended, a => a.PayloadJson!.Contains(LoopTripRecorder.NoticeAction, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_a_ward_the_trip_is_still_recorded_and_the_gate_refuses_at_the_point_of_use()
    {
        var events = new FakeGuardEvents();
        var writer = new FakeWriter();
        using var sp = Host(false, events, writer);
        var trip = new LoopTrip(Guid.NewGuid(), "ping_pong", "too many bounces", [_a]);

        Assert.IsType<UnavailablePsychWardGate>(sp.GetRequiredService<IPsychWardGate>());
        await sp.GetRequiredService<ILoopTripHandler>().HandleAsync(trip, CancellationToken.None);

        Assert.Single(events.Rows);
        Assert.Single(writer.Appended);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sp.GetRequiredService<IPsychWardGate>().AdmitAsync(trip, CancellationToken.None));
    }

    [Fact]
    public async Task The_ryusei_admission_puts_the_trigger_targets_in_the_ward()
    {
        using var sp = Host(true, new FakeGuardEvents(), new FakeWriter());
        var ward = sp.GetRequiredService<IPsychWardService>();

        await new WardPsychWardAdmission(ward).AdmitAsync(
            new PsychWardAdmission(Guid.NewGuid(), RyuseiRefusal.DailyFireCapReached, "ryusei_daily_cap", [_a, _b, _a]), CancellationToken.None);

        var overview = await ward.GetOverviewAsync(CancellationToken.None);
        Assert.Equal(2, overview.ActiveStays.Count);
        Assert.All(overview.ActiveStays, s => Assert.Equal(WardTrigger.LoopGuard, s.Trigger));
    }

    [Fact]
    public async Task Owner_only_admission_mode_refuses_the_ryusei_admission()
    {
        using var sp = Host(true, new FakeGuardEvents(), new FakeWriter(), new PsychWardSettings { AdmissionMode = WardAdmissionMode.OwnerOnly });
        var ward = sp.GetRequiredService<IPsychWardService>();

        await new WardPsychWardAdmission(ward).AdmitAsync(
            new PsychWardAdmission(Guid.NewGuid(), RyuseiRefusal.DailyFireCapReached, "ryusei_daily_cap", [_a]), CancellationToken.None);

        Assert.Empty((await ward.GetOverviewAsync(CancellationToken.None)).ActiveStays);
    }

    [Fact]
    public async Task The_unavailable_ryusei_admission_does_not_throw()
    {
        await new UnavailablePsychWardAdmission(NullLogger.Instance).AdmitAsync(
            new PsychWardAdmission(Guid.NewGuid(), RyuseiRefusal.DailyFireCapReached, "ryusei_daily_cap", [_a]), CancellationToken.None);
    }
}
