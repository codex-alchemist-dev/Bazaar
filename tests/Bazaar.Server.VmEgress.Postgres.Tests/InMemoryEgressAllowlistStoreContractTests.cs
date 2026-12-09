namespace Bazaar.Server.VmEgress.Postgres.Tests;

/// <summary>The contract, run against the test fake the other egress suites use.</summary>
public sealed class InMemoryEgressAllowlistStoreContractTests : EgressAllowlistStoreContract
{
    protected override Task<IEgressAllowlistStore> OpenAsync(CancellationToken ct) => Task.FromResult<IEgressAllowlistStore>(new InMemoryEgressAllowlistStore());
}
