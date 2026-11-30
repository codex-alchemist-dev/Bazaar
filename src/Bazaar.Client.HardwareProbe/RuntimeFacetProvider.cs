using System.Globalization;
using System.Runtime.InteropServices;

namespace Bazaar.Client.HardwareProbe;

/// <summary>
/// The one provider every head can use: facts the .NET runtime already knows (logical threads, process architecture, the memory the runtime
/// may use). It is OS-agnostic and reads no file, runs no tool and sends nothing. GPU, NPU and thermal facts need a head's own provider
/// (doc 74 section 5.6); without one those attributes stay absent and the tier for them is the floor.
/// </summary>
public sealed class RuntimeFacetProvider : IClientFacetProvider
{
    public const string Id = "client.runtime";

    public string ProviderId => Id;

    public Task<FacetResult> ProbeAsync(CancellationToken cancellationToken)
    {
        var claims = new List<FacetClaim>
        {
            new("cpu", "cpu:0", "logical_threads", Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture), Id, ClaimConfidence.Reported),
            new("cpu", "cpu:0", "architecture", RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(), Id, ClaimConfidence.Reported),
        };
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (memory > 0)
        {
            claims.Add(new FacetClaim("memory", "memory:0", "total_bytes", memory.ToString(CultureInfo.InvariantCulture), Id, ClaimConfidence.Reported));
        }

        return Task.FromResult(new FacetResult(claims, []));
    }
}
