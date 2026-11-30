using Bazaar.Contracts.Soul;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Identity.Retirement;
using Bazaar.Server.Souls.Retirement;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Tests.Identity.Retirement;

public sealed class RetirementRevokerTests
{
    private static readonly DateTimeOffset _start = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PassportRevoker_WithActiveLeases_RevokesThemAndReportsDone()
    {
        var store = new InMemoryCredentialLeaseStore(new FakeTimeProvider(_start));
        var subject = new SoulRetirementSubject(Guid.CreateVersion7(), Guid.CreateVersion7());
        var agentId = subject.AgentId.ToString("D");
        await IssueAsync(store, agentId);
        await IssueAsync(store, agentId);

        var status = await new PassportRevoker(store).RevokeAsync(subject, TestContext.Current.CancellationToken);

        Assert.Equal(RetirementStepStatus.Done, status);
        Assert.Empty(await store.ListActiveAsync(agentId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PassportRevoker_WithNoActiveLeases_ReportsAlreadyDone()
    {
        var store = new InMemoryCredentialLeaseStore(new FakeTimeProvider(_start));
        var subject = new SoulRetirementSubject(Guid.CreateVersion7(), Guid.CreateVersion7());

        var status = await new PassportRevoker(store).RevokeAsync(subject, TestContext.Current.CancellationToken);

        Assert.Equal(RetirementStepStatus.AlreadyDone, status);
    }

    [Fact]
    public async Task PassportRevoker_OnASecondRun_ReportsAlreadyDone()
    {
        var store = new InMemoryCredentialLeaseStore(new FakeTimeProvider(_start));
        var subject = new SoulRetirementSubject(Guid.CreateVersion7(), Guid.CreateVersion7());
        await IssueAsync(store, subject.AgentId.ToString("D"));
        var revoker = new PassportRevoker(store);

        await revoker.RevokeAsync(subject, TestContext.Current.CancellationToken);
        var second = await revoker.RevokeAsync(subject, TestContext.Current.CancellationToken);

        Assert.Equal(RetirementStepStatus.AlreadyDone, second);
    }

    [Fact]
    public async Task PassportRevoker_LeavesOtherAgentsLeasesAlone()
    {
        var store = new InMemoryCredentialLeaseStore(new FakeTimeProvider(_start));
        var subject = new SoulRetirementSubject(Guid.CreateVersion7(), Guid.CreateVersion7());
        var otherAgentId = Guid.CreateVersion7().ToString("D");
        await IssueAsync(store, subject.AgentId.ToString("D"));
        await IssueAsync(store, otherAgentId);

        await new PassportRevoker(store).RevokeAsync(subject, TestContext.Current.CancellationToken);

        Assert.Single(await store.ListActiveAsync(otherAgentId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TokenRevoker_CallsRevocationWithTheAgentId_AndReportsDone()
    {
        var identity = new RecordingIdentityService();
        var subject = new SoulRetirementSubject(Guid.CreateVersion7(), Guid.CreateVersion7());

        var status = await new TokenRevoker(identity).RevokeAsync(subject, TestContext.Current.CancellationToken);

        Assert.Equal(RetirementStepStatus.Done, status);
        var scope = Assert.IsType<AgentRevocation>(Assert.Single(identity.Scopes));
        Assert.Equal(subject.AgentId.ToString("D"), scope.AgentId);
    }

    private static async Task IssueAsync(InMemoryCredentialLeaseStore store, string agentId)
    {
        var issued = await store.IssueAsync(
            new LeaseId(Guid.CreateVersion7()),
            agentId,
            new CredentialId(Guid.CreateVersion7()),
            "github:read",
            _start.AddMinutes(5),
            approvalId: null,
            TestContext.Current.CancellationToken);
        Assert.NotNull(issued);
    }

    private sealed class RecordingIdentityService : IIdentityService
    {
        public List<RevocationScope> Scopes { get; } = [];

        public Task<AccessDecision> RequestAccessAsync(AccessRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Not used by the retirement tests.");

        public Task RevokeAsync(RevocationScope scope, CancellationToken ct = default)
        {
            Scopes.Add(scope);
            return Task.CompletedTask;
        }
    }
}
