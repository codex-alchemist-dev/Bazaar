using Bazaar.Server.Portability.Sandbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>Doc 44 section 8.3 and DECISIONS-LOG round 39: each OS provider registers its own confinement behind its own platform guard.</summary>
public sealed class ParserConfinementProviderComponentTests
{
    private static ServiceProvider Compose()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        new PortabilitySandboxLinuxComponent().AddServices(services, configuration);
        new PortabilitySandboxWindowsComponent().AddServices(services, configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void The_linux_provider_registers_the_linux_confinement_on_linux()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux host");
        using var provider = Compose();

        Assert.IsType<LinuxParserConfinement>(provider.GetRequiredService<IParserConfinement>());
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void The_windows_provider_registers_the_job_object_confinement_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows host");
        using var provider = Compose();

        Assert.IsType<WindowsJobObjectConfinement>(provider.GetRequiredService<IParserConfinement>());
    }

    [Fact]
    public void No_confinement_is_registered_on_an_os_with_no_provider()
    {
        Assert.SkipWhen(OperatingSystem.IsLinux() || OperatingSystem.IsWindows(), "an OS with no provider");
        using var provider = Compose();

        Assert.Null(provider.GetService<IParserConfinement>());
    }
}
