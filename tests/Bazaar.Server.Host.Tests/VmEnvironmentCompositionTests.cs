using Bazaar.Server.Host.Composition;
using Cdax.Core;

namespace Bazaar.Server.Host.Tests;

/// <summary>The host loads the environment convergence component (docs/design/16 "Environment convergence") after the VM module, so it can wrap the VM module's provisioner.</summary>
public sealed class VmEnvironmentCompositionTests
{
    [Fact]
    public void The_component_is_listed_once_and_after_the_vms_component()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToList();
        Assert.Single(manifests, m => m.Id == "vm-environment");

        var ordered = ComponentGraph.Order(manifests).Select(m => m.Id).ToList();
        Assert.True(ordered.IndexOf("vms") < ordered.IndexOf("vm-environment"));
    }
}
