using Bazaar.Server.Host.Composition;
using Bazaar.Server.Portability.Sandbox;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>Doc 44 section 8.3 and DECISIONS-LOG round 39: the Host picks the parser confinement provider for the running OS.</summary>
public sealed class ParserConfinementCompositionTests
{
    [Fact]
    public void The_host_composes_the_linux_provider_on_linux()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux host");

        Assert.IsType<LinuxParserConfinement>(ParserConfinementComposition.ForCurrentOs());
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void The_host_composes_the_job_object_provider_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows host");

        Assert.IsType<WindowsJobObjectConfinement>(ParserConfinementComposition.ForCurrentOs());
    }

    [Fact]
    public void The_host_composes_the_neutral_fallback_on_an_os_with_no_provider()
    {
        Assert.SkipWhen(OperatingSystem.IsLinux() || OperatingSystem.IsWindows(), "an OS with no provider");

        Assert.IsType<TreeKillOnlyConfinement>(ParserConfinementComposition.ForCurrentOs());
    }

    [Fact]
    public void Provider_registration_puts_one_parser_confinement_in_the_container()
    {
        var services = new ServiceCollection();
        services.AddBazaarProviders();

        using var provider = services.BuildServiceProvider();

        Assert.Equal(ParserConfinementComposition.ForCurrentOs().Name, provider.GetRequiredService<IParserConfinement>().Name);
    }
}
