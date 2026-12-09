using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Testing.Postgres;
using Npgsql;

namespace Bazaar.Server.Vms.Tests.Environments;

/// <summary>The <c>backend</c> column of <c>golden_image</c> and <c>environment_vm</c> (migration 0002) against a real PostgreSQL.</summary>
public sealed class EnvironmentBackendKeyTests(VmDb db) : IClassFixture<VmDb>
{
    private static readonly DateTimeOffset _later = VmDb.Epoch.AddMinutes(5);

    [Fact]
    public async Task Backend_key_round_trips_on_golden_images_and_vms()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        var image = new GoldenImageRecord(
            Guid.CreateVersion7(), VmOs.Linux, 900, new string('b', 64), "1.0.0", GoldenImageState.Ready, VmDb.Epoch, VmBackendKeys.Kvm);
        await db.Repository.InsertGoldenImageAsync(image, ct);
        Assert.Equal(VmBackendKeys.Kvm, (await db.Repository.GetGoldenImageAsync(image.Id, ct))!.Backend);

        var vm = new EnvironmentVmRecord(
            Guid.CreateVersion7(), Guid.CreateVersion7(), VmOs.Linux, image.Id, null, VmState.Absent, 2, 2048, 30, VmDb.Epoch, VmDb.Epoch);
        await db.Repository.InsertVmAsync(vm with { Backend = VmBackendKeys.HyperV }, ct);
        Assert.Equal(VmBackendKeys.HyperV, (await db.Repository.GetVmAsync(vm.Id, ct))!.Backend);

        Assert.True(await db.Repository.SetBackendRefAsync(vm.Id, "fake-ref", VmBackendKeys.Kvm, _later, null, ct));
        var read = await db.Repository.GetVmAsync(vm.Id, ct);
        Assert.Equal("fake-ref", read!.BackendRef);
        Assert.Equal(VmBackendKeys.Kvm, read.Backend);
    }

    [Fact]
    public async Task Rows_without_a_backend_key_read_back_as_null()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        var image = await db.InsertImageAsync(VmOs.Windows);
        var vm = await db.InsertVmAsync(Guid.CreateVersion7(), image.Id, VmOs.Windows, VmState.Absent);

        Assert.Null((await db.Repository.GetGoldenImageAsync(image.Id, ct))!.Backend);
        Assert.Null((await db.Repository.GetVmAsync(vm.Id, ct))!.Backend);
    }

    [Fact]
    public async Task The_database_refuses_an_unknown_backend_key()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await using var cmd = db.DataSource.CreateCommand("""
            UPDATE environment_vm SET backend = 'vmware' WHERE id = @id
            """);
        var image = await db.InsertImageAsync(VmOs.Linux);
        var vm = await db.InsertVmAsync(Guid.CreateVersion7(), image.Id, VmOs.Linux, VmState.Absent);
        cmd.Parameters.AddWithValue("id", vm.Id);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        Assert.Equal("23514", ex.SqlState);
    }
}
