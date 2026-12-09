using System.Runtime.Versioning;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>
/// The Windows launcher provider for the confined runner (doc 48 section 2.1 "Command runner profile", PROPOSED). On a Windows host it registers
/// <see cref="WindowsConfinedLauncher"/> as the <see cref="IConfinedCommandLauncher"/>; on any other host it registers nothing, so the confined runner is absent and verification fails closed.
/// Windows-only APIs are allowed here because this is the provider.
/// </summary>
public sealed class VerificationConfinedWindowsComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "verification-confined-windows",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: [],
        Provides: ["feature:verification-confined-windows"],
        Description: "Windows launcher for the confined verification runner: a dedicated local user, a write-restricted token, a job and a user-SID filter, behind a fail-closed self-probe.",
        Tags: ["coding", "verification", "security", "provider", "windows-only"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        AddLauncher(services, ReadOptions(configuration.GetSection(ConfinedWindowsOptions.SectionName)));
    }

    [SupportedOSPlatform("windows")]
    private static void AddLauncher(IServiceCollection services, ConfinedWindowsOptions options) =>
        services.AddSingleton<IConfinedCommandLauncher>(_ => new WindowsConfinedLauncher(options));

    private static ConfinedWindowsOptions ReadOptions(IConfigurationSection section)
    {
        var options = new ConfinedWindowsOptions();
        if (section["ControlRoot"] is { Length: > 0 } root)
        {
            options.ControlRoot = root;
        }

        if (section["StubDirectory"] is { Length: > 0 } stub)
        {
            options.StubDirectory = stub;
        }

        if (section["DotnetHostPath"] is { Length: > 0 } dotnet)
        {
            options.DotnetHostPath = dotnet;
        }

        if (int.TryParse(section["ProxyPort"], System.Globalization.CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536)
        {
            options.ProxyPort = port;
        }

        if (int.TryParse(section["ActiveProcessLimit"], System.Globalization.CultureInfo.InvariantCulture, out var processes) && processes > 0)
        {
            options.ActiveProcessLimit = processes;
        }

        if (int.TryParse(section["ProcessMemoryLimitMb"], System.Globalization.CultureInfo.InvariantCulture, out var memory) && memory > 0)
        {
            options.ProcessMemoryLimitMb = memory;
        }

        foreach (var dir in section.GetSection("ToolDirectories").GetChildren().Select(c => c.Value).OfType<string>())
        {
            options.ToolDirectories.Add(dir);
        }

        foreach (var dir in section.GetSection("ReadableDirectories").GetChildren().Select(c => c.Value).OfType<string>())
        {
            options.ReadableDirectories.Add(dir);
        }

        foreach (var child in section.GetSection("Environment").GetChildren())
        {
            if (child.Value is { } value)
            {
                options.Environment[child.Key] = value;
            }
        }

        return options;
    }
}
