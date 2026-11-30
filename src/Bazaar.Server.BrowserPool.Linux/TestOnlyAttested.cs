using Bazaar.Server.BrowserPool.Abstractions;

namespace Bazaar.Server.BrowserPool.Linux;

/// <summary>Attests everything. Reachable only through the internal constructor used with <c>requireLinux: false</c> in unit tests.</summary>
internal sealed class TestOnlyAttested : IPoolVmAttestation
{
    public string? Problem() => null;
}
