using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.ReaderSessions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.HandoverInbox;

/// <summary>
/// The hand-over inbox module (docs/design/15 "Hand-over rows and delivery", docs/design/06 "Wake model"). Connects reader
/// sessions to the agent runtime without either knowing the other: <see cref="IHandoverInbox"/> wakes the actor with a
/// <c>handover</c> inbox item, and <see cref="HandoverContextSource"/> renders the accepted hand-over into that turn's context
/// through <c>IActorHandoverDelivery</c>. Without the reader-sessions module there is no delivery service, the context source adds
/// nothing, and a hand-over is never delivered.
/// </summary>
public sealed class HandoverInboxComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "handover-inbox",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["agent-turns", "reader-sessions"],
        Provides: ["feature:handover-inbox"],
        Description: "Delivers hand-over notes into an actor's inbox and turn context.",
        Tags: ["agents", "chat"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton<IHandoverInbox>(sp => new InboxHandoverNotifier(sp.GetRequiredService<IInboxStore>()));
        services.AddSingleton<IContextSource>(sp => new HandoverContextSource(sp.GetService<IActorHandoverDelivery>()));
    }
}
