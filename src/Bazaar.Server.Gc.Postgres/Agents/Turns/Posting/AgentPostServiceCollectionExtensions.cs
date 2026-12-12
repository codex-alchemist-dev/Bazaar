using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Posting;
using Bazaar.Server.Gc.Mentions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Gc.Postgres;

/// <summary>
/// Registration for the agent post sink. The host must also register <c>IGcLogWriter</c> and <c>IGcBodyCodec</c>
/// (<c>AddBazaarGcWire</c>), an <c>ILoopGuard</c> and the shared <c>NpgsqlDataSource</c>.
/// </summary>
public static class AgentPostServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="GcAgentPostSink"/> as the <see cref="IAgentPostSink"/>, with <see cref="SqlGcMentionDirectory"/> as
    /// its <see cref="IGcMentionDirectory"/> and <see cref="InboxRowWriter"/> as its <see cref="IInboxRowWriter"/>, so agent
    /// posts carry validated mentions and write mention inbox rows. The principal handle store is registered by the Mentions component.
    /// Every registration is skipped when the host already set one.
    /// </summary>
    public static IServiceCollection AddGcAgentPostSink(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IGcMentionDirectory, SqlGcMentionDirectory>();
        services.TryAddSingleton<IInboxRowWriter, InboxRowWriter>();
        services.TryAddSingleton(sp => GcAgentPostOptions.From(sp.GetService<IConfiguration>()));
        services.TryAddSingleton<Bazaar.Server.Gc.Refs.IEntryRefStore, EntryRefStore>();
        services.TryAddSingleton<IAgentPostRefWriter, EntryRefAgentPostWriter>();
        services.TryAddSingleton<IAgentPostSink, GcAgentPostSink>();
        return services;
    }
}
