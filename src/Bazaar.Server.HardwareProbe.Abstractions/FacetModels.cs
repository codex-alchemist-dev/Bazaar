namespace Bazaar.Server.HardwareProbe;

/// <summary>The kind of device a facet claim is about (doc 74 section 5.1).</summary>
public enum FacetKind
{
    /// <summary>Processor.</summary>
    Cpu,

    /// <summary>System memory.</summary>
    Memory,

    /// <summary>Graphics adapter.</summary>
    Gpu,

    /// <summary>Neural processing unit.</summary>
    Npu,

    /// <summary>Disk or volume.</summary>
    Disk,

    /// <summary>Network adapter.</summary>
    Network,

    /// <summary>CPU virtualization and hypervisor capability.</summary>
    Virtualization,

    /// <summary>Battery, UPS.</summary>
    Power,

    /// <summary>Thermal zones and throttling.</summary>
    Thermal,
}

/// <summary>How much to trust a claim. Higher wins outright in a merge (doc 74 section 5.1).</summary>
public enum ClaimConfidence
{
    /// <summary>From an external report the operator supplied.</summary>
    Imported = 0,

    /// <summary>A value known to be unreliable, such as the capped 32-bit WMI adapter RAM.</summary>
    Heuristic = 1,

    /// <summary>What an API reports, for example a Vulkan heap size.</summary>
    Reported = 2,

    /// <summary>The OS source of record, for example the registry's 64-bit video memory size.</summary>
    Authoritative = 3,
}

/// <summary>Whether a provider applies to the running machine (doc 74 section 5.1). Not applicable is neither an error nor a selection.</summary>
public enum ProbeApplicability
{
    /// <summary>The provider can contribute on this host.</summary>
    Applicable,

    /// <summary>Wrong OS or the needed tool is missing: contributes nothing.</summary>
    NotApplicable,
}

/// <summary>One fact about one device, from one provider, with how much to trust it (doc 74 section 5.1).</summary>
/// <param name="Kind">The device kind.</param>
/// <param name="DeviceKey">Stable key such as <c>gpu:pci:10de:2684</c>, <c>cpu:0</c>. Names are display only.</param>
/// <param name="Attribute">Attribute such as <c>vram_bytes</c>, <c>vendor</c>, <c>discrete</c>, <c>driver_version</c>, <c>model</c>.</param>
/// <param name="Value">Canonical invariant text.</param>
/// <param name="Source">Provider source such as <c>windows.registry</c> or <c>vulkan.heap</c>.</param>
/// <param name="Confidence">How much to trust it.</param>
public sealed record FacetClaim(FacetKind Kind, string DeviceKey, string Attribute, string Value, string Source, ClaimConfidence Confidence);

/// <summary>A probe note: a code, never content. Examples: <c>lspci.missing</c>, <c>wmi.timeout</c>, <c>claim.conflict</c>.</summary>
public sealed record ProbeNote(string Code, string Detail);

/// <summary>What one provider found.</summary>
public sealed record FacetResult(IReadOnlyList<FacetClaim> Claims, IReadOnlyList<ProbeNote> Notes)
{
    /// <summary>A result with nothing in it.</summary>
    public static FacetResult Empty { get; } = new([], []);

    /// <summary>No facts and one explanatory note.</summary>
    public static FacetResult Degraded(string code, string detail) => new([], [new ProbeNote(code, detail)]);
}

/// <summary>What a probe run knows about the device being probed.</summary>
/// <param name="DeviceId">The device: <c>server</c> or a client device id.</param>
public sealed record ProbeContext(string DeviceId);

/// <summary>
/// A provider module's contribution of facts (doc 74 section 5.1). Every enabled provider registers one; the hardware probe runs all
/// of them and merges the claims. A provider that does not apply reports <see cref="ProbeApplicability.NotApplicable"/>.
/// </summary>
public interface IHardwareFacetProvider
{
    /// <summary>Stable provider id, for example <c>linux</c> or <c>windows</c>.</summary>
    string ProviderId { get; }

    /// <summary>Whether this provider applies on this host.</summary>
    ProbeApplicability Applicability { get; }

    /// <summary>Probes. Never throws for a missing tool: that is a note and no claims.</summary>
    Task<FacetResult> ProbeAsync(ProbeContext context, CancellationToken ct);
}
