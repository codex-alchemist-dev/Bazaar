using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Provisioning;
using Bazaar.Server.Vms.Tests.Environments;
using Bazaar.Testing.Postgres;

namespace Bazaar.Server.Vms.Tests.Provisioning;

/// <summary>The backend-less guest row (doc 16 "Rows for the process guest") against a real PostgreSQL.</summary>
public sealed class GuestVmRegistrarTests(VmDb db) : IClassFixture<VmDb>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private GuestVmRegistrar Sut => new(db.Repository, db.Repository, TimeProvider.System);

    [Fact]
    public async Task Records_a_running_linux_row_and_a_second_call_returns_the_same_vm()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var agent = Guid.NewGuid();

        var first = await Sut.EnsureRunningLinuxVmAsync(agent, "process-guest-a", Ct);
        var second = await Sut.EnsureRunningLinuxVmAsync(agent, "process-guest-a", Ct);

        Assert.Equal(first.VmId, second.VmId);
        Assert.Equal(VmRunState.Running, first.State);
        Assert.Equal("process-guest-a", first.BackendRef);
        Assert.Single(await db.Repository.ListVmsForAgentAsync(agent, Ct));
    }

    [Fact]
    public async Task Two_agents_share_one_retired_placeholder_image_that_provisioning_never_picks()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        await Sut.EnsureRunningLinuxVmAsync(Guid.NewGuid(), "process-guest-b", Ct);
        await Sut.EnsureRunningLinuxVmAsync(Guid.NewGuid(), "process-guest-c", Ct);

        var image = await db.Repository.GetGoldenImageAsync(GuestVmRegistrar.PlaceholderImageId, Ct);

        Assert.Equal(GoldenImageState.Retired, image!.State);
        var newest = await db.Repository.GetNewestReadyGoldenImageAsync(VmOs.Linux, Ct);
        Assert.NotEqual(GuestVmRegistrar.PlaceholderImageId, newest?.Id);
    }

    [Fact]
    public async Task The_recorded_row_is_listed_as_running_by_the_directory_mapping()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var agent = Guid.NewGuid();
        var vm = await Sut.EnsureRunningLinuxVmAsync(agent, "process-guest-d", Ct);

        Assert.Contains(await db.Repository.ListRunningVmsAsync(Ct), r => r.Id == vm.VmId && r.BackendRef == "process-guest-d");
    }

    [Fact]
    public async Task Retiring_a_recorded_row_retires_it_once_and_a_later_call_records_a_fresh_one()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var agent = Guid.NewGuid();
        var vm = await Sut.EnsureRunningLinuxVmAsync(agent, "process-guest-e", Ct);

        await Sut.RetireAsync(vm.VmId, Ct);
        await Sut.RetireAsync(vm.VmId, Ct);
        await Sut.RetireAsync(Guid.NewGuid(), Ct);

        Assert.Equal(VmState.Retired, (await db.Repository.GetVmAsync(vm.VmId, Ct))!.State);
        Assert.DoesNotContain(await db.Repository.ListRunningVmsAsync(Ct), r => r.Id == vm.VmId);
        var fresh = await Sut.EnsureRunningLinuxVmAsync(agent, "process-guest-e", Ct);
        Assert.NotEqual(vm.VmId, fresh.VmId);
    }
}
