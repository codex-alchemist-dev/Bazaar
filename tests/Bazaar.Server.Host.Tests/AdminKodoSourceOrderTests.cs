using Bazaar.Server.Host.Composition;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// Doc 58 4a: <c>OpsPorts</c> registers its file-backed <c>IAdminKodoSource</c> with <c>TryAdd</c> so the Kodo module's in-process source wins in the
/// server. That only holds when Kodo is composed first, so the order the host really uses is checked, and so is which registration is left.
/// </summary>
public sealed class AdminKodoSourceOrderTests
{
    [Fact]
    public void Kodo_is_composed_before_ops_ports_in_the_host_order()
    {
        var order = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();

        Assert.True(order.IndexOf("kodo") >= 0 && order.IndexOf("ops-ports") >= 0);
        Assert.True(order.IndexOf("kodo") < order.IndexOf("ops-ports"), "ops-ports must come after kodo so TryAdd leaves Kodo's own IAdminKodoSource");
    }

    [Fact]
    public void The_kodo_registration_is_the_one_left_when_both_are_composed_in_host_order()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        foreach (var manifest in ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)))
        {
            if (manifest.Id is "kodo" or "ops-ports")
            {
                HostComponents.All.Single(c => c.Manifest.Id == manifest.Id).AddServices(services, configuration);
            }
        }

        var left = services.Single(d => d.ServiceType.FullName == "Bazaar.Server.WebAdmin.IAdminKodoSource");

        Assert.Contains("Bazaar.Server.Kodo", left.ImplementationFactory!.Method.DeclaringType!.FullName);
        Assert.DoesNotContain("OpsPorts", left.ImplementationFactory.Method.DeclaringType.FullName);
    }
}
