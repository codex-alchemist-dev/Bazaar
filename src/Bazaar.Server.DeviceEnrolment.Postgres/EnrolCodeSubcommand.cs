using Bazaar.Host.Subcommands;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.DeviceEnrolment.Postgres;

/// <summary>
/// <c>Bazaar.Server.Host enrol-code</c> (doc 32 section 5b): prints the one-time console code for the owner's first device. It is a
/// thin caller of <see cref="EnrolCodeCommand"/>; the rules (no owner, owner already enrolled) live in the module. The code is
/// printed once, single use, valid 15 minutes. Returns 0 when a code was issued and 1 when refused. Run it on the server host.
/// Contributed through <see cref="IHostSubcommand"/> (BAZAAR-COMPONENTS section 3.3, PROPOSED).
/// </summary>
public sealed class EnrolCodeSubcommand : ICdaxModule, IHostSubcommand
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "device-enrolment-command",
        Version: "0.1.0",
        Kind: ComponentKind.Adapter,
        DependsOn: ["device-enrolment"],
        Provides: ["host:subcommand:enrol-code"],
        Description: "Operator command enrol-code: prints the single-use console code for the owner's first device.",
        Tags: ["identity", "operator", "adapter"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public string Name => "enrol-code";

    /// <inheritdoc />
    public string Summary => "enrol-code: print the one-time console code for the owner's first device (doc 32 section 5b).";

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
    }

    /// <inheritdoc />
    public async Task<int> RunAsync(HostSubcommandContext context, string[] args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length != 0)
        {
            await context.Output.WriteLineAsync("usage: enrol-code".AsMemory(), ct);
            return 1;
        }

        try
        {
            var dataSource = await context.Database.OpenCurrentAsync(ct);
            return await EnrolCodeCommand.RunAsync(dataSource, context.Output, DateTimeOffset.UtcNow, ct);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FileNotFoundException or HostSubcommandRefusedException)
        {
            await context.Output.WriteLineAsync($"Enrolment code not issued: {ex.Message}".AsMemory(), ct);
            return 1;
        }
    }
}
