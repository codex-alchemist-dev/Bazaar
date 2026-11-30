using Bazaar.Server.BrowserPool.Abstractions;

namespace Bazaar.Server.BrowserPool.Linux.Tests;

/// <summary>Stands in for the pool VM marker in tests that really run on the test machine.</summary>
public sealed class AllowAttestation : IPoolVmAttestation
{
    public string? Problem() => null;
}
