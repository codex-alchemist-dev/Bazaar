namespace Bazaar.Server.HardwareProbe;

/// <summary>What other modules know that changes how serious a drift is (doc 74 section 8.1). All optional: the defaults are the quiet ones.</summary>
public sealed record DriftHints
{
    /// <summary>A hint set with nothing in it.</summary>
    public static DriftHints None { get; } = new();

    /// <summary>Device keys a ledger pool depends on: removing one is an error.</summary>
    public IReadOnlySet<string> PooledDevices { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Refused driver builds (doc 31) as <c>deviceKey|version</c>.</summary>
    public IReadOnlySet<string> RefusedDrivers { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>True when a VM backend is configured, so lost virtualization is an error.</summary>
    public bool VmBackendConfigured { get; init; }
}

/// <summary>Supplies <see cref="DriftHints"/>. The VM lifecycle and the ledger implement it; without one the hints are empty.</summary>
public interface IDriftHintSource
{
    /// <summary>The current hints.</summary>
    Task<DriftHints> GetAsync(CancellationToken ct);
}
