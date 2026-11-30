using Bazaar.Contracts.Modules;

namespace Bazaar.Sdk.Tests;

public sealed class SdkManifestTests
{
    [Fact]
    public void Manifest_PassesModuleManifestValidator()
    {
        ModuleManifestResult result = ModuleManifestValidator.Validate(SdkManifest.Manifest);

        Assert.True(result.IsValid, string.Join("; ", result.Issues.Select(i => i.Code)));
        Assert.Equal(SdkManifest.Id, SdkManifest.Manifest.Id);
    }
}
