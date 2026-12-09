using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Vms.Tests.Environments;

/// <summary>
/// The one-time backend backfill (<see cref="VmBackendBackfill"/>) against a real PostgreSQL. The class shares one database, so each
/// test asserts on its own rows and on the totals it can see, not on the absolute counts.
/// </summary>
public sealed class EnvironmentBackendBackfillTests(VmDb db) : IClassFixture<VmDb>
{
    [Fact]
    public async Task The_backfill_sets_the_legacy_key_on_null_rows_and_a_second_run_changes_nothing()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        var image = await db.InsertImageAsync(VmOs.Linux);
        var vm = await db.InsertVmAsync(Guid.CreateVersion7(), image.Id, VmOs.Linux, VmState.Stopped);
        var backfill = new VmBackendBackfill(db.Repository);

        var first = await backfill.RunAsync(VmBackendKeys.Kvm, ct);

        Assert.Equal(VmBackendKeys.Kvm, first.Backend);
        Assert.True(first.ImagesBackfilled >= 1);
        Assert.True(first.VmsBackfilled >= 1);
        Assert.Equal(0, first.ImagesWithoutBackend);
        Assert.Equal(0, first.VmsWithoutBackend);
        Assert.Equal(VmBackendKeys.Kvm, (await db.Repository.GetGoldenImageAsync(image.Id, ct))!.Backend);
        Assert.Equal(VmBackendKeys.Kvm, (await db.Repository.GetVmAsync(vm.Id, ct))!.Backend);

        var second = await backfill.RunAsync(VmBackendKeys.Kvm, ct);

        Assert.Equal(0, second.ImagesBackfilled);
        Assert.Equal(0, second.VmsBackfilled);
        Assert.Equal(0, second.ImagesWithoutBackend);
        Assert.Equal(0, second.VmsWithoutBackend);
    }

    [Fact]
    public async Task The_backfill_never_overwrites_a_key_that_is_already_set()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        var image = await db.InsertImageAsync(VmOs.Windows);
        var vm = await db.InsertVmAsync(Guid.CreateVersion7(), image.Id, VmOs.Windows, VmState.Stopped);
        Assert.True(await db.Repository.SetBackendRefAsync(vm.Id, "ref-1", VmBackendKeys.WindowsSandbox, VmDb.Epoch, null, ct));

        await new VmBackendBackfill(db.Repository).RunAsync(VmBackendKeys.HyperV, ct);

        Assert.Equal(VmBackendKeys.WindowsSandbox, (await db.Repository.GetVmAsync(vm.Id, ct))!.Backend);
    }

    [Fact]
    public async Task With_no_configured_backend_the_null_rows_stay_null_and_are_counted()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        var image = await db.InsertImageAsync(VmOs.Linux);
        var vm = await db.InsertVmAsync(Guid.CreateVersion7(), image.Id, VmOs.Linux, VmState.Stopped);

        var report = await new VmBackendBackfill(db.Repository).RunAsync(null, ct);

        Assert.Null(report.Backend);
        Assert.Equal(0, report.ImagesBackfilled);
        Assert.Equal(0, report.VmsBackfilled);
        Assert.True(report.ImagesWithoutBackend >= 1);
        Assert.True(report.VmsWithoutBackend >= 1);
        Assert.Null((await db.Repository.GetGoldenImageAsync(image.Id, ct))!.Backend);
        Assert.Null((await db.Repository.GetVmAsync(vm.Id, ct))!.Backend);
    }

    [Fact]
    public async Task The_backfill_refuses_a_key_that_is_not_a_legacy_backend()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<ArgumentException>(() => new VmBackendBackfill(db.Repository).RunAsync("vmware", ct));
    }
}
