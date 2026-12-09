using Bazaar.Server.Host.Composition;
using Bazaar.Server.VmImageBuild.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The host loads the golden image build component (docs/design/16 "Golden image build"). Loading registers the builders and runs no
/// program: qemu-img and libguestfs are started only when a build is asked for.
/// </summary>
public sealed class VmImageBuildCompositionTests
{
    [Fact]
    public void The_component_is_listed_once_and_after_the_vms_component()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToList();
        Assert.Single(manifests, m => m.Id == "vm-image-build");

        var ordered = ComponentGraph.Order(manifests).Select(m => m.Id).ToList();
        Assert.True(ordered.IndexOf("vms") < ordered.IndexOf("vm-image-build"));
    }

    [Fact]
    public void Loading_it_registers_the_linux_builder_and_the_windows_seam()
    {
        var component = HostComponents.All.Single(c => c.Manifest.Id == "vm-image-build");
        var services = new ServiceCollection();
        component.AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var builders = provider.GetServices<IGuestImageBuilder>().ToList();
        Assert.Contains(builders, b => b.Os == VmGuestOs.Linux);
        Assert.Contains(builders, b => b.Os == VmGuestOs.Windows);
    }

    [Fact]
    public async Task The_windows_seam_refuses_without_starting_anything()
    {
        var component = HostComponents.All.Single(c => c.Manifest.Id == "vm-image-build");
        var services = new ServiceCollection();
        component.AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var windows = provider.GetServices<IGuestImageBuilder>().Single(b => b.Os == VmGuestOs.Windows);
        var result = await windows.BuildAsync(
            new GuestImageBuildRequest(VmGuestOs.Windows, 1, "/b", new string('a', 64), "/a", "0.1.1", "/o"),
            TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.NotSupported, result.Outcome);
    }
}
