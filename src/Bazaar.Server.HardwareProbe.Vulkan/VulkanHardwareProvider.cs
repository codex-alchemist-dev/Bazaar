using System.Globalization;

namespace Bazaar.Server.HardwareProbe.Vulkan;

/// <summary>One physical device as the Vulkan loader reports it. The VRAM and PCI ids are optional because the existing probe does not expose them yet.</summary>
/// <param name="Name">Device name.</param>
/// <param name="DeviceType">The Vulkan device type text, for example <c>DiscreteGpu</c>, <c>IntegratedGpu</c>, <c>Cpu</c>.</param>
/// <param name="ApiVersion">Supported API version text.</param>
/// <param name="MeshShaderExtension">True when mesh shading is offered.</param>
/// <param name="DeviceLocalHeapBytes">Size of the largest device-local heap, when the source reads it.</param>
/// <param name="PciVendorId">PCI vendor id (hex), when the source reads it.</param>
/// <param name="PciDeviceId">PCI device id (hex), when the source reads it.</param>
public sealed record VulkanDeviceSnapshot(
    string Name,
    string DeviceType,
    string ApiVersion,
    bool MeshShaderExtension,
    long? DeviceLocalHeapBytes = null,
    string? PciVendorId = null,
    string? PciDeviceId = null);

/// <summary>What the Vulkan loader offers on this host.</summary>
/// <param name="Available">False when the loader is missing or found no device.</param>
/// <param name="Reason">Why it is not available, or empty.</param>
/// <param name="Devices">The devices.</param>
public sealed record VulkanSnapshot(bool Available, string Reason, IReadOnlyList<VulkanDeviceSnapshot> Devices);

/// <summary>
/// The port over the existing Vulkan probe (doc 74 section 12.2). <c>Bazaar.Constellation.Vulkan.VulkanProbe</c> sits in a rendering
/// library that pulls Vortice and belongs to the clients, and implementation projects may reference only their own Abstractions, so
/// this module does not reference it: the host composes an adapter that maps <c>VulkanProbe.Run()</c> onto this port. The adapter is
/// not built here, and the probe needs a small extension to read device-local heaps and PCI ids (doc 74 section 12.2).
/// </summary>
public interface IVulkanDeviceSource
{
    /// <summary>Reads the devices. Never throws for a missing loader: that is <c>Available = false</c>.</summary>
    VulkanSnapshot Read();
}

/// <summary>
/// The Vulkan facet provider (doc 74 section 12.2). It adds <see cref="ClaimConfidence.Reported"/> GPU facts: name, discrete or
/// integrated, API version, mesh shader support and, when the source has it, the device-local heap as VRAM. Without PCI ids the key is
/// the name hash, so these claims describe the device by name until the probe reports ids.
/// </summary>
public sealed class VulkanHardwareProvider(IVulkanDeviceSource source) : IHardwareFacetProvider
{
    /// <summary>The fact name of mesh shader support.</summary>
    public const string MeshShaders = "mesh_shaders";

    /// <summary>The fact name of the Vulkan API version.</summary>
    public const string VulkanApiVersion = "vulkan_api_version";

    /// <inheritdoc />
    public string ProviderId => "vulkan";

    /// <inheritdoc />
    public ProbeApplicability Applicability => ProbeApplicability.Applicable;

    /// <inheritdoc />
    public Task<FacetResult> ProbeAsync(ProbeContext context, CancellationToken ct)
    {
        VulkanSnapshot snapshot;
        try
        {
            snapshot = source.Read();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or NotSupportedException or InvalidOperationException)
        {
            return Task.FromResult(FacetResult.Degraded("vulkan.failed", ex.GetType().Name));
        }

        if (!snapshot.Available)
        {
            return Task.FromResult(FacetResult.Degraded("vulkan.unavailable", "no usable Vulkan device"));
        }

        var claims = new List<FacetClaim>();
        var index = 0;
        foreach (var d in snapshot.Devices)
        {
            var key = d.PciVendorId is not null && d.PciDeviceId is not null
                ? HardwareFacts.GpuPciKey(GpuClassifier.Normalise(d.PciVendorId), GpuClassifier.Normalise(d.PciDeviceId))
                : HardwareFacts.HashedKey("gpu:name", d.Name, index);
            index++;
            claims.Add(C(key, HardwareFacts.Name, d.Name));
            claims.Add(C(key, HardwareFacts.ComputeApi, "vulkan"));
            claims.Add(C(key, VulkanApiVersion, d.ApiVersion));
            claims.Add(C(key, MeshShaders, d.MeshShaderExtension ? "true" : "false"));
            if (IsDiscrete(d.DeviceType) is { } discrete)
            {
                claims.Add(C(key, HardwareFacts.Discrete, discrete ? "true" : "false"));
            }

            if (d.DeviceLocalHeapBytes is { } heap and > 0)
            {
                claims.Add(C(key, HardwareFacts.VramBytes, heap.ToString(CultureInfo.InvariantCulture)));
            }
        }

        return Task.FromResult(new FacetResult(claims, []));
    }

    private static FacetClaim C(string key, string attribute, string value) =>
        new(FacetKind.Gpu, key, attribute, value, "vulkan.device", ClaimConfidence.Reported);

    // Only the two GPU types say anything about discreteness; a software or virtual device leaves the fact absent.
    private static bool? IsDiscrete(string deviceType) => deviceType.Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant() switch
    {
        "discretegpu" => true,
        "integratedgpu" => false,
        _ => null,
    };
}
