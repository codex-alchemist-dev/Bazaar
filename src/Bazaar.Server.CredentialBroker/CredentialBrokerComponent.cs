using System.Collections.Immutable;
using System.Globalization;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CredentialBroker;

/// <summary>
/// The credential broker component (doc 15, doc 48 section 10). It registers the broker, the rotation service and the rotation scheduler
/// (<c>AddBazaarCredentialBroker</c>). Settings come from <c>Bazaar:CredentialBroker</c>: <c>DefaultLeaseMinutes</c>, <c>MaxLeaseMinutes</c>
/// and <c>Rotation:&lt;class&gt;:IntervalHours</c>. Settings may only tighten the shipped floor. With no database the broker is the
/// unavailable stand-in, the host still starts, and readiness warns that the broker is not available.
/// </summary>
public sealed class CredentialBrokerComponent : ICdaxModule
{
    /// <summary>The component manifest, available without an instance.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: CredentialBrokerModule.ModuleId,
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        // Each is optional: without it the broker (or the rotation service) resolves to its unavailable stand-in and refuses.
        SoftDependsOn: ["audit", "security", "identity", "degradation"],
        Provides: ["feature:credential-broker"],
        Description: "Issues short-lived, single-repository or cookie-reference credential leases to agents, with instant revoke and key rotation.",
        Tags: ["secrets", "security"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest, ModuleProbe.Of(
            "broker-available (needs a database and the lease, kill-switch and audit services)",
            sp => sp.GetService<ICredentialBroker>() is null or UnavailableCredentialBroker ? ProbeOutcome.NotWired : ProbeOutcome.Ok));
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddBazaarCredentialBroker(Read(configuration.GetSection(CredentialBrokerOptions.ConfigurationSection)));
    }

    internal static CredentialBrokerOptions Read(IConfigurationSection section)
    {
        var defaults = new CredentialBrokerOptions();
        var intervals = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cls in section.GetSection("Rotation").GetChildren())
        {
            if (Int(cls["IntervalHours"]) is { } hours)
            {
                intervals[cls.Key] = hours;
            }
        }

        return defaults with
        {
            DefaultLeaseMinutes = Int(section["DefaultLeaseMinutes"]) ?? defaults.DefaultLeaseMinutes,
            MaxLeaseMinutes = Int(section["MaxLeaseMinutes"]) ?? defaults.MaxLeaseMinutes,
            RotationIntervalHours = intervals.ToImmutable(),
        };
    }

    private static int? Int(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
