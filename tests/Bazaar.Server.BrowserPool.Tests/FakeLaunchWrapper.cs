using Bazaar.Server.BrowserPool.Abstractions;

namespace Bazaar.Server.BrowserPool.Tests;

/// <summary>A stand-in launch wrapper: a fixed prefix, and a record of the limits it was asked for. No platform program is named here.</summary>
internal sealed class FakeLaunchWrapper : IPoolLaunchWrapper
{
    public static readonly string[] Prefix = ["wrap-scope", "--"];

    public int Calls { get; private set; }

    public PoolLaunchLimits? LastLimits { get; private set; }

    public IReadOnlyList<string> ScopePrefix(PoolLaunchLimits limits)
    {
        Calls++;
        LastLimits = limits;
        return Prefix;
    }
}
