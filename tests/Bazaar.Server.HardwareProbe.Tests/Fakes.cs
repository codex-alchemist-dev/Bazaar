using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.HardwareProbe.Tests;

/// <summary>An audit log that keeps what it was given.</summary>
internal sealed class RecordingAuditLog : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public bool Fail { get; set; }

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        if (Fail)
        {
            throw new InvalidOperationException("audit down");
        }

        Entries.Add(e);
        return Task.CompletedTask;
    }
}

/// <summary>A provider that returns what it was built with, optionally throwing or hanging.</summary>
internal sealed class FakeProvider(string id, FacetResult result, ProbeApplicability applicability = ProbeApplicability.Applicable) : IHardwareFacetProvider
{
    public string ProviderId => id;

    public ProbeApplicability Applicability => applicability;

    public bool Throw { get; init; }

    public bool Hang { get; init; }

    public Task<FacetResult> ProbeAsync(ProbeContext context, CancellationToken ct)
    {
        if (Throw)
        {
            throw new InvalidOperationException("secret driver text");
        }

        if (Hang)
        {
            return Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => result, ct);
        }

        return Task.FromResult(result);
    }
}

internal sealed class RecordingPublisher : IDriftEventPublisher
{
    public List<DriftEvent> Events { get; } = [];

    public Task PublishAsync(DriftEvent e, CancellationToken ct)
    {
        Events.Add(e);
        return Task.CompletedTask;
    }
}

internal sealed class ThrowingPublisher : IDriftEventPublisher
{
    public Task PublishAsync(DriftEvent e, CancellationToken ct) => throw new InvalidOperationException("sink down");
}

internal static class Claims
{
    public static FacetClaim C(FacetKind kind, string key, string attribute, string value, string source, ClaimConfidence confidence) =>
        new(kind, key, attribute, value, source, confidence);

    public static FacetResult Result(params FacetClaim[] claims) => new(claims, []);

    public static MergedFact F(FacetKind kind, string key, string attribute, string value, string source = "t", ClaimConfidence confidence = ClaimConfidence.Reported) =>
        new(kind, key, attribute, value, source, confidence);

    public static HardwareProfile Profile(IEnumerable<MergedFact> facts, int version = 1, string source = "os_probe", DeviceClass deviceClass = DeviceClass.Server) =>
        new("server", version, DateTimeOffset.UnixEpoch, deviceClass, source, [.. facts], []);

    public const long Gib = 1024L * 1024 * 1024;

    /// <summary>A 16-thread, 32 GB host with a 12 GB discrete GPU and usable virtualization.</summary>
    public static MergedFact[] Typical() =>
    [
        F(FacetKind.Cpu, HardwareFacts.CpuKey, HardwareFacts.LogicalThreads, "16"),
        F(FacetKind.Memory, HardwareFacts.MemoryKey, HardwareFacts.TotalBytes, (32 * Gib).ToString(System.Globalization.CultureInfo.InvariantCulture)),
        F(FacetKind.Gpu, "gpu:pci:10de:2684", HardwareFacts.VramBytes, (12 * Gib).ToString(System.Globalization.CultureInfo.InvariantCulture)),
        F(FacetKind.Disk, "disk:abc:0", HardwareFacts.TotalBytes, (1024 * Gib).ToString(System.Globalization.CultureInfo.InvariantCulture)),
        F(FacetKind.Virtualization, HardwareFacts.VirtualizationKey, HardwareFacts.Usable, "true"),
    ];
}
