namespace Bazaar.Server.Host.Tests;

/// <summary>The sealed storage file zeroer is registered by its OS provider component behind its own guard, not by a host OS check (doc 03, doc 61).</summary>
public sealed class SealedStorageProviderGateTests
{
    [Fact]
    public void The_host_composition_lists_both_sealed_storage_providers()
    {
        var ids = Bazaar.Server.Host.Composition.HostComponents.All.Select(c => c.Manifest.Id).ToList();

        Assert.Contains("sealed-storage-linux", ids);
        Assert.Contains("sealed-storage-windows", ids);
    }
}
