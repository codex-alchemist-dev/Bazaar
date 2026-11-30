using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.HardwareProbe.Vulkan.Tests;

internal sealed class FakeVulkan(VulkanSnapshot? snapshot = null, Exception? throws = null) : IVulkanDeviceSource
{
    public VulkanSnapshot Read() => throws is not null ? throw throws : snapshot!;
}

/// <summary>The Vulkan provider over its port (doc 74 section 12.2).</summary>
public sealed class VulkanProviderTests
{
    private static Task<FacetResult> ProbeAsync(IVulkanDeviceSource source) =>
        new VulkanHardwareProvider(source).ProbeAsync(new ProbeContext("server"), TestContext.Current.CancellationToken);

    private static string? Value(FacetResult r, string attribute) => r.Claims.FirstOrDefault(c => c.Attribute == attribute)?.Value;

    [Fact]
    public async Task A_discrete_device_yields_reported_claims_with_pci_key_and_heap_vram()
    {
        var result = await ProbeAsync(new FakeVulkan(new VulkanSnapshot(true, string.Empty,
            [new VulkanDeviceSnapshot("NVIDIA GeForce RTX 4070", "DiscreteGpu", "1.4.303", true, 12884901888, "0x10DE", "0x2786")])));

        Assert.All(result.Claims, c => Assert.Equal(ClaimConfidence.Reported, c.Confidence));
        Assert.All(result.Claims, c => Assert.Equal("gpu:pci:10de:2786", c.DeviceKey));
        Assert.Equal("true", Value(result, "discrete"));
        Assert.Equal("12884901888", Value(result, "vram_bytes"));
        Assert.Equal("true", Value(result, VulkanHardwareProvider.MeshShaders));
        Assert.Equal("vulkan", Value(result, "compute_api"));
    }

    [Fact]
    public async Task Without_pci_ids_the_key_is_a_stable_name_hash_and_vram_is_absent()
    {
        var snapshot = new VulkanSnapshot(true, string.Empty, [new VulkanDeviceSnapshot("Intel(R) Arc(TM) B580", "DiscreteGpu", "1.3", false)]);

        var first = await ProbeAsync(new FakeVulkan(snapshot));
        var second = await ProbeAsync(new FakeVulkan(snapshot));

        Assert.StartsWith("gpu:name:", first.Claims[0].DeviceKey, StringComparison.Ordinal);
        Assert.Equal(first.Claims[0].DeviceKey, second.Claims[0].DeviceKey);
        Assert.Null(Value(first, "vram_bytes"));
    }

    [Theory]
    [InlineData("IntegratedGpu", "false")]
    [InlineData("INTEGRATED_GPU", "false")]
    [InlineData("Cpu", null)]
    [InlineData("VirtualGpu", null)]
    public async Task Only_gpu_types_say_anything_about_discreteness(string type, string? expected)
    {
        var result = await ProbeAsync(new FakeVulkan(new VulkanSnapshot(true, string.Empty, [new VulkanDeviceSnapshot("d", type, "1.3", false)])));

        Assert.Equal(expected, Value(result, "discrete"));
    }

    [Fact]
    public async Task An_unavailable_loader_is_a_note_and_no_facts()
    {
        var result = await ProbeAsync(new FakeVulkan(new VulkanSnapshot(false, "no loader", [])));

        Assert.Empty(result.Claims);
        Assert.Equal("vulkan.unavailable", Assert.Single(result.Notes).Code);
    }

    [Fact]
    public async Task A_loader_that_throws_is_a_note_with_the_exception_type_only()
    {
        var result = await ProbeAsync(new FakeVulkan(throws: new DllNotFoundException("libvulkan.so.1 secret path")));

        Assert.Empty(result.Claims);
        var note = Assert.Single(result.Notes);
        Assert.Equal("vulkan.failed", note.Code);
        Assert.DoesNotContain("secret", note.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_registered_source_the_component_degrades_instead_of_failing()
    {
        var services = new ServiceCollection();
        new HardwareProbeVulkanComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        var result = await provider.GetServices<IHardwareFacetProvider>().Single().ProbeAsync(new ProbeContext("server"), TestContext.Current.CancellationToken);

        Assert.Equal("vulkan.unavailable", Assert.Single(result.Notes).Code);
    }

    [Fact]
    public void The_manifest_is_a_provider_that_depends_on_hardware_probe_only()
    {
        var m = HardwareProbeVulkanComponent.ManifestDefinition;

        Assert.Equal("hardware-probe-vulkan", m.Id);
        Assert.Equal(Cdax.Core.ComponentKind.Provider, m.Kind);
        Assert.Equal(["hardware-probe"], m.DependsOn);
        Assert.False(m.EnabledByDefault);
    }
}
