using Bazaar.Server.Modules.Health;
using Bazaar.Server.VmImageBuild.Abstractions;
using Bazaar.Server.Vms.Images;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.VmImageBuild;

/// <summary>
/// The golden image builders as a Bazaar Component (docs/design/16 "Golden image build", PROPOSED). Loading registers the Linux/KVM builder and
/// the Windows seam as <see cref="IGuestImageBuilder"/>; it starts no process and touches no file. A build runs only when something calls
/// <see cref="IGuestImageBuilder.BuildAsync"/> (the <c>scripts/vm/build-linux-golden-image.sh</c> command today).
/// </summary>
public sealed class VmImageBuildComponent : ICdaxModule
{
    /// <summary>The manifest, available without constructing the component.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vm-image-build",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["vms"],
        Provides: ["vm-image-build:builder"],
        Description: "Builds and verifies sealed golden VM images with the guest agent baked in (Linux/KVM today; Hyper-V is a later wave).",
        Tags: ["vm", "images"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);

        // Bound once at start so a bad setting stops the host rather than the first build.
        var options = VmImageBuildOptions.Bind(configuration);
        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IImageToolRunner, ProcessImageToolRunner>();
        services.TryAddSingleton<IImageFileSystem, PhysicalImageFileSystem>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IGuestImageBuilder, LinuxKvmImageBuilder>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IGuestImageBuilder, WindowsGuestImageBuilder>());

        // The registration service builds its registrar from the VM database's two ports when they exist, and logs and does nothing otherwise.
        services.AddHostedService<GoldenImageRegistrationService>();
    }
}
