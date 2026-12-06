using Bazaar.Server.Host.Composition;
using Microsoft.AspNetCore.Builder;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// The configuration sources the service and the <c>migrate</c> subcommand share, so both read the same settings and agree on which
/// components are on (and so which migrations apply). It starts from the default web host sources (appsettings files, user secrets in
/// Development, unprefixed environment variables, the command line) and adds the legacy module settings, the host bootstrap port (the
/// owner's install set) and the volume and KEK host configuration.
/// </summary>
public static class HostConfigurationSetup
{
    /// <summary>Adds the host-specific sources to <paramref name="builder"/>, after the default sources it already holds.</summary>
    public static WebApplicationBuilder ApplyHostSources(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        LegacyModuleSettings.Apply(builder.Configuration);
        builder.RunHostBootstrap(HostComponents.All);
        builder.Configuration.AddVolumeHostConfig();
        builder.Configuration.AddKekHostConfig();
        return builder;
    }

    /// <summary>The configuration the host would run with for <paramref name="args"/>, without building the service graph.</summary>
    public static IConfiguration Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.ApplyHostSources();
        return builder.Configuration;
    }
}
