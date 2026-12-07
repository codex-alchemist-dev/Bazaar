namespace Bazaar.Server.DeviceEnrolment.Tests;

public sealed class EnrolCodeServiceTests
{
    private sealed class Owners(EnrolOwner? owner) : IEnrolOwnerDirectory
    {
        public Task<EnrolOwner?> FindActiveOwnerAsync(CancellationToken ct = default) => Task.FromResult(owner);
    }

    private sealed class Audit : IEnrolCodeAudit
    {
        public List<(Guid Human, DateTimeOffset Expires)> Rows { get; } = [];

        public Task IssuedAsync(Guid humanId, DateTimeOffset at, DateTimeOffset expiresAt, CancellationToken ct = default)
        {
            Rows.Add((humanId, expiresAt));
            return Task.CompletedTask;
        }
    }

    private static readonly DateTimeOffset _now = new(2026, 12, 7, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Issues_a_live_code_for_the_owner_and_audits_without_the_code()
    {
        var owner = Guid.NewGuid();
        var store = new MemoryStore();
        var audit = new Audit();
        var service = new EnrolCodeService(new Owners(new EnrolOwner(owner, false)), store, audit);

        var result = await service.IssueFirstDeviceCodeAsync(_now, TestContext.Current.CancellationToken);

        Assert.Equal(EnrolCodeStatus.Issued, result.Status);
        Assert.Equal(_now.AddMinutes(15), result.ExpiresAt);
        var hash = ConsoleEnrolmentCode.Hash(result.Code);
        Assert.NotNull(hash);
        Assert.True(await store.IsCodeLiveAsync(hash, owner, _now, TestContext.Current.CancellationToken));
        Assert.False(await store.IsCodeLiveAsync(hash, Guid.NewGuid(), _now, TestContext.Current.CancellationToken));
        Assert.False(await store.IsCodeLiveAsync(hash, owner, _now.AddMinutes(16), TestContext.Current.CancellationToken));
        Assert.Single(audit.Rows);
    }

    [Fact]
    public async Task No_owner_or_already_enrolled_owner_gets_no_code()
    {
        var store = new MemoryStore();
        var audit = new Audit();

        var none = await new EnrolCodeService(new Owners(null), store, audit).IssueFirstDeviceCodeAsync(_now, TestContext.Current.CancellationToken);
        var enrolled = await new EnrolCodeService(new Owners(new EnrolOwner(Guid.NewGuid(), true)), store, audit).IssueFirstDeviceCodeAsync(_now, TestContext.Current.CancellationToken);

        Assert.Equal(EnrolCodeStatus.NoOwner, none.Status);
        Assert.Equal(EnrolCodeStatus.AlreadyEnrolled, enrolled.Status);
        Assert.Null(none.Code);
        Assert.Null(enrolled.Code);
        Assert.Empty(audit.Rows);
    }
}
