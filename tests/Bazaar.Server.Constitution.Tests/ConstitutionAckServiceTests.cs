using Bazaar.Server.Company.Constitution;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Company.Constitution;

public class ConstitutionAckServiceTests
{
    private const string _old = "1111111111111111111111111111111111111111";
    private const string _current = "2222222222222222222222222222222222222222";
    private const string _newer = "3333333333333333333333333333333333333333";

    private static readonly Guid _ada = Guid.Parse("00000000-0000-7000-8000-00000000000a");
    private static readonly Guid _bob = Guid.Parse("00000000-0000-7000-8000-00000000000b");

    private sealed class FakeAcceptedSource(string? commit) : IAcceptedConstitutionSource
    {
        public string? Commit { get; set; } = commit;

        public Task<string?> GetAcceptedCommitAsync(CancellationToken ct) => Task.FromResult(Commit);
    }

    private sealed class FakeAckStore : IConstitutionAckStore
    {
        private readonly List<ConstitutionAck> _rows = [];

        public Task<bool> RecordAsync(ConstitutionAck ack, CancellationToken ct)
        {
            if (_rows.Any(r => r.SoulId == ack.SoulId && r.SoulVersion == ack.SoulVersion && r.ConstitutionCommit == ack.ConstitutionCommit))
                return Task.FromResult(false);
            _rows.Add(ack);
            return Task.FromResult(true);
        }

        public Task<ConstitutionAck?> GetLatestAsync(Guid soulId, CancellationToken ct)
        {
            var latest = _rows
                .Where(r => r.SoulId == soulId)
                .OrderByDescending(r => r.AckedAt)
                .ThenByDescending(r => r.SoulVersion)
                .Cast<ConstitutionAck?>()
                .FirstOrDefault();
            return Task.FromResult(latest);
        }
    }

    private static (ConstitutionAckService Service, FakeAcceptedSource Source, FakeAckStore Store, FakeTimeProvider Clock) Build(string? accepted)
    {
        var source = new FakeAcceptedSource(accepted);
        var store = new FakeAckStore();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));
        return (new ConstitutionAckService(source, store, clock), source, store, clock);
    }

    [Fact]
    public async Task Acknowledging_the_commit_in_force_is_recorded()
    {
        var (service, _, _, _) = Build(_current);

        var outcome = await service.AcknowledgeAsync(_ada, 1, _current, TestContext.Current.CancellationToken);

        Assert.Equal(ConstitutionAckOutcome.Recorded, outcome);
    }

    [Fact]
    public async Task Repeating_the_same_soul_version_and_commit_is_already_recorded()
    {
        var (service, _, _, _) = Build(_current);
        await service.AcknowledgeAsync(_ada, 1, _current, TestContext.Current.CancellationToken);

        var outcome = await service.AcknowledgeAsync(_ada, 1, _current, TestContext.Current.CancellationToken);

        Assert.Equal(ConstitutionAckOutcome.AlreadyRecorded, outcome);
    }

    [Fact]
    public async Task A_new_soul_version_on_the_same_commit_is_recorded_again()
    {
        var (service, _, _, _) = Build(_current);
        await service.AcknowledgeAsync(_ada, 1, _current, TestContext.Current.CancellationToken);

        var outcome = await service.AcknowledgeAsync(_ada, 2, _current, TestContext.Current.CancellationToken);

        Assert.Equal(ConstitutionAckOutcome.Recorded, outcome);
    }

    [Fact]
    public async Task With_no_accepted_commit_nothing_is_acknowledged()
    {
        var (service, _, _, _) = Build(null);

        var outcome = await service.AcknowledgeAsync(_ada, 1, _current, TestContext.Current.CancellationToken);

        Assert.Equal(ConstitutionAckOutcome.NoAcceptedConstitution, outcome);
    }

    [Fact]
    public async Task An_older_commit_is_not_the_current_commit()
    {
        var (service, _, _, _) = Build(_current);

        var outcome = await service.AcknowledgeAsync(_ada, 1, _old, TestContext.Current.CancellationToken);

        Assert.Equal(ConstitutionAckOutcome.NotCurrentCommit, outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("gggggggggggggggggggggggggggggggggggggggg")]
    [InlineData("22222222222222222222222222222222222222222")]
    public async Task A_bad_sha_is_invalid(string commit)
    {
        var (service, _, _, _) = Build(_current);

        var outcome = await service.AcknowledgeAsync(_ada, 1, commit, TestContext.Current.CancellationToken);

        Assert.Equal(ConstitutionAckOutcome.Invalid, outcome);
    }

    [Fact]
    public async Task An_empty_soul_id_is_invalid()
    {
        var (service, _, _, _) = Build(_current);

        var outcome = await service.AcknowledgeAsync(Guid.Empty, 1, _current, TestContext.Current.CancellationToken);

        Assert.Equal(ConstitutionAckOutcome.Invalid, outcome);
    }

    [Fact]
    public async Task A_soul_version_below_one_is_invalid()
    {
        var (service, _, _, _) = Build(_current);

        var outcome = await service.AcknowledgeAsync(_ada, 0, _current, TestContext.Current.CancellationToken);

        Assert.Equal(ConstitutionAckOutcome.Invalid, outcome);
    }

    [Fact]
    public async Task With_no_accepted_commit_a_soul_is_denied_and_nothing_is_required()
    {
        var (service, _, _, _) = Build(null);

        var decision = await service.CheckActivationAsync(_ada, TestContext.Current.CancellationToken);

        Assert.False(decision.Allowed);
        Assert.Equal(ConstitutionGateReason.NoAcceptedConstitution, decision.Reason);
        Assert.Null(decision.RequiredCommit);
    }

    [Fact]
    public async Task A_soul_that_never_acknowledged_is_not_acknowledged()
    {
        var (service, _, _, _) = Build(_current);

        var decision = await service.CheckActivationAsync(_ada, TestContext.Current.CancellationToken);

        Assert.False(decision.Allowed);
        Assert.Equal(ConstitutionGateReason.NotAcknowledged, decision.Reason);
        Assert.Equal(_current, decision.RequiredCommit);
    }

    [Fact]
    public async Task A_soul_that_acknowledged_the_commit_in_force_is_allowed()
    {
        var (service, _, _, _) = Build(_current);
        await service.AcknowledgeAsync(_ada, 1, _current, TestContext.Current.CancellationToken);

        var decision = await service.CheckActivationAsync(_ada, TestContext.Current.CancellationToken);

        Assert.Equal(new ConstitutionGateDecision(true, ConstitutionGateReason.None, _current), decision);
    }

    [Fact]
    public async Task A_new_accepted_commit_outdates_every_acknowledgement_until_the_soul_acknowledges_it()
    {
        var (service, source, _, clock) = Build(_current);
        await service.AcknowledgeAsync(_ada, 1, _current, TestContext.Current.CancellationToken);

        clock.Advance(TimeSpan.FromMinutes(5));
        source.Commit = _newer;

        var outdated = await service.CheckActivationAsync(_ada, TestContext.Current.CancellationToken);
        Assert.False(outdated.Allowed);
        Assert.Equal(ConstitutionGateReason.AcknowledgementOutdated, outdated.Reason);
        Assert.Equal(_newer, outdated.RequiredCommit);

        Assert.Equal(ConstitutionAckOutcome.NotCurrentCommit, await service.AcknowledgeAsync(_ada, 1, _current, TestContext.Current.CancellationToken));
        Assert.Equal(ConstitutionAckOutcome.Recorded, await service.AcknowledgeAsync(_ada, 1, _newer, TestContext.Current.CancellationToken));

        var allowed = await service.CheckActivationAsync(_ada, TestContext.Current.CancellationToken);
        Assert.Equal(new ConstitutionGateDecision(true, ConstitutionGateReason.None, _newer), allowed);
    }

    [Fact]
    public async Task One_souls_acknowledgement_does_not_allow_another_soul()
    {
        var (service, _, _, _) = Build(_current);
        await service.AcknowledgeAsync(_ada, 1, _current, TestContext.Current.CancellationToken);

        var other = await service.CheckActivationAsync(_bob, TestContext.Current.CancellationToken);

        Assert.False(other.Allowed);
        Assert.Equal(ConstitutionGateReason.NotAcknowledged, other.Reason);
        Assert.Equal(_current, other.RequiredCommit);
    }

    [Fact]
    public void The_component_registers_the_ack_service_over_the_source_and_store()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAcceptedConstitutionSource>(new FakeAcceptedSource(_current));
        services.AddSingleton<IConstitutionAckStore>(new FakeAckStore());

        new ConstitutionComponent().AddServices(services, new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();
        Assert.IsType<ConstitutionAckService>(provider.GetRequiredService<IConstitutionAckService>());
    }
}
