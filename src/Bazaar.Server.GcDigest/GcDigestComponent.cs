using Bazaar.Degradation;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Gc.Consumers;
using Bazaar.Server.Gc.Members;
using Bazaar.Server.Gc.Read;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Wire.Sync;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.GcDigest;

/// <summary>
/// The GC digest module (docs/design/06 "Wake model", DECISIONS-LOG C08). The wake producer for unmentioned messages (and the DM
/// wake): it turns new human and owner messages into <c>gc_digest</c> inbox rows through <c>IInboxStore</c>, so a message that
/// mentions no agent still reaches the agents in the GC at the next digest. It needs the GC component and the agent runtime's
/// inbox store, and starts only when both resolve. <c>Bazaar:GcDigest:Enabled</c> switches it off.
/// </summary>
public sealed class GcDigestComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "gc-digest",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: ["gc"],
        SoftDependsOn: ["agent-turns"],
        Provides: ["feature:gc-digest"],
        // The inbox store (IInboxStore) is the agent runtime's; the producer idles without it.
        Description: "Builds periodic digests of group chat activity so agents and people can catch up on what changed.",
        Tags: ["chat", "agents"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = new GcDigestOptions();
        var section = configuration.GetSection(GcDigestOptions.SectionName);
        if (bool.TryParse(section["Enabled"], out var enabled))
            options.Enabled = enabled;
        if (double.TryParse(section["IntervalHours"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var hours))
            options.IntervalHours = hours;
        if (double.TryParse(section["CatchUpWindowHours"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var window))
            options.CatchUpWindowHours = window;
        if (int.TryParse(section["BatchSize"], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var batch))
            options.BatchSize = batch;
        options.Validate();
        services.TryAddSingleton(options);
        services.TryAddSingleton<IDigestCadence>(_ => new IntervalDigestCadence(TimeSpan.FromHours(options.IntervalHours)));
        services.TryAddSingleton(TimeProvider.System);

        if (!options.Enabled)
            return;

        services.AddSingleton<IContextSource, DigestContextSource>();

        // The producer writes digest rows through the agent inbox (soft dependency). Without it the producer idles and the host still starts.
        services.AddHostedServiceOrIdle("gc-digest", "producer", [typeof(IInboxStore)], sp => new GcDigestProducer(
            sp.GetRequiredService<IGcNotificationSource>(),
            sp.GetRequiredService<IGcAgentContextReader>(),
            sp.GetRequiredService<IGcMembershipSource>(),
            sp.GetRequiredService<IInboxStore>(),
            sp.GetRequiredService<IDigestCadence>(),
            sp.GetRequiredService<GcDigestOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<GcDigestProducer>>(),
            sp.GetService<IConsumerCursorStore>()));
    }
}
