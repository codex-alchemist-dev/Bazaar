namespace Bazaar.Server.HardwareProbe.Tests;

/// <summary>Vendor and discrete-versus-integrated rules (doc 74 section 5.2), with the real strings that broke Resibo.</summary>
public sealed class GpuClassifierTests
{
    [Theory]
    [InlineData("intel", "Intel(R) Graphics", false)]                    // Arrow Lake integrated GPUs report this generic name
    [InlineData("intel", "Intel(R) Arc(TM) B580 Graphics", true)]
    [InlineData("intel", "Intel(R) Arc(TM) A770", true)]
    [InlineData("intel", "Intel(R) Iris(R) Xe Graphics", false)]
    [InlineData("intel", "Intel(R) Iris(R) Xe MAX Graphics", true)]
    [InlineData("nvidia", "NVIDIA GeForce RTX 4070", true)]
    [InlineData("amd", "AMD Radeon RX 7800 XT", true)]
    [InlineData("amd", "AMD Radeon(TM) Graphics", false)]
    [InlineData("amd", "AMD Radeon Graphics", false)]
    [InlineData("amd", "AMD Radeon(TM) Vega 8 Graphics", false)]
    [InlineData("unknown", "Some Adapter", false)]
    public void Discrete_follows_vendor_and_name(string vendor, string name, bool discrete) =>
        Assert.Equal(discrete, GpuClassifier.IsDiscrete(vendor, name));

    [Theory]
    [InlineData("10DE", "nvidia")]
    [InlineData("0x1002", "amd")]
    [InlineData("8086", "intel")]
    [InlineData("ffff", "unknown")]
    public void Vendor_names_come_from_pci_vendor_ids(string id, string vendor) =>
        Assert.Equal(vendor, GpuClassifier.VendorName(id));

    [Fact]
    public void Pci_ids_are_lower_case_without_the_prefix()
    {
        Assert.Equal("10de", GpuClassifier.Normalise("0x10DE"));
        Assert.Equal("0042", GpuClassifier.Normalise("42"));
        Assert.Equal("gpu:pci:10de:2684", HardwareFacts.GpuPciKey("10DE", "2684"));
    }

    [Fact]
    public void A_name_hash_key_is_stable_and_never_contains_the_name()
    {
        var a = HardwareFacts.HashedKey("gpu:name", "NVIDIA GeForce RTX 4070", 0);

        Assert.Equal(a, HardwareFacts.HashedKey("gpu:name", "NVIDIA GeForce RTX 4070", 0));
        Assert.NotEqual(a, HardwareFacts.HashedKey("gpu:name", "NVIDIA GeForce RTX 4070", 1));
        Assert.DoesNotContain("NVIDIA", a, StringComparison.OrdinalIgnoreCase);
    }
}
