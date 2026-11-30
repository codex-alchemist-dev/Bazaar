using Bazaar.Server.Gc.Write;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PipelineSink = Bazaar.Server.Mail.Inbound.IInboundMailSink;

namespace Bazaar.Server.Mail.Delivery;

/// <summary>
/// Inbound delivery and outbound submission for the built-in mail server (Provider, doc 22 WP4 and WP6; PROPOSED). It supplies the real
/// <see cref="Bazaar.Server.Mail.BuiltIn.IInboundMailSink"/> and <see cref="IMailSubmissionSink"/> in place of the deferring default that
/// answers 451. Every part it uses is optional and degrades instead of failing: without the mail pipeline or the store the receiver keeps
/// its deferring default; without the reader or the GC it stores only. The services are registered by
/// <see cref="MailDeliveryServiceCollectionExtensions.AddBazaarMailDelivery"/>, which the host calls like the other mail providers.
/// </summary>
public sealed class MailDeliveryComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mail-delivery",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        SoftDependsOn: ["mail", "mail-builtin", "reader-sessions", "gc", "column-seal"],
        Provides: ["mail:delivery:builtin"],
        EnabledByDefault: false,
        Description: "Delivers screened inbound mail to the agent's inbox GC through the reader session, and sends submitted mail through the tier gate.",
        Tags: ["mail", "smtp", "delivery"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(
            Manifest,
            ModuleProbe.Resolves<IMailDeliveryStore>("delivery-store"),
            // Not wired without a durable outbound store; broken when the retry worker keeps failing or a message was given up (never silent).
            ModuleProbe.Of("outbound-worker", sp =>
                sp.GetService<OutboundDispatcherHolder>()?.Value is null ? ProbeOutcome.NotWired
                : sp.GetService<OutboundWorkerState>() is { Healthy: false } ? ProbeOutcome.Broken
                : ProbeOutcome.Ok));
    }
}

/// <summary>Composition point for inbound delivery and submission, called by the host after the built-in mail server's own.</summary>
public static class MailDeliveryServiceCollectionExtensions
{
    /// <summary>
    /// Replaces the built-in server's deferring sinks (in either call order) with <see cref="InboundDeliverySink"/> and
    /// <see cref="SubmissionDeliverySink"/>. A sink falls back to the deferring default when what it cannot do without is missing: the
    /// inbound sink needs the mail pipeline sink and an <see cref="IMailDeliveryStore"/>, the submission sink needs the mailbox store and the
    /// send ledger. The reader route (<see cref="IMailTriage"/>, a router or <see cref="IMailboxAgentDirectory"/> with <see cref="IGcProvisioner"/>,
    /// and a poster or <see cref="IGcLogWriter"/>) is optional: without all of it, mail is stored only. The tier gate defaults to
    /// <see cref="ApprovalRequiredTierGate"/>, which fails closed.
    /// </summary>
    public static IServiceCollection AddBazaarMailDelivery(this IServiceCollection services, Action<OutboundOptions>? configureOutbound = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var outboundOptions = new OutboundOptions();
        configureOutbound?.Invoke(outboundOptions);
        services.TryAddSingleton(outboundOptions.Normalized());
        services.TryAddSingleton<OutboundWorkerState>();
        // The durable outbound store is optional: without an IOutboundMailStore the holder is empty, the worker idles and the sink keeps
        // its in-memory send.
        services.TryAddSingleton(sp => new OutboundDispatcherHolder(sp.GetService<IOutboundMailStore>() is { } store
            && sp.GetService<IOutboundTierGate>() is { } gate
            && sp.GetService<IOutboundBackendResolver>() is { } resolver
            && sp.GetService<ISendLedger>() is { } ledger
            ? new OutboundDispatcher(store, gate, resolver, ledger, sp.GetRequiredService<OutboundOptions>(), sp.GetService<TimeProvider>(), sp.GetService<ILogger<OutboundDispatcher>>())
            : null));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, OutboundRetryWorker>());
        services.TryAddSingleton<IOutboundTierGate, ApprovalRequiredTierGate>();
        services.TryAddSingleton<IOutboundBackendResolver, SingleBackendResolver>();

        // Replace, not TryAdd: the built-in server registers the deferring defaults with TryAdd, so these win whichever call runs first.
        services.Replace(ServiceDescriptor.Singleton<Bazaar.Server.Mail.BuiltIn.IInboundMailSink>(sp =>
        {
            var pipeline = sp.GetService<PipelineSink>();
            var store = sp.GetService<IMailDeliveryStore>();
            if (pipeline is null || store is null)
            {
                return new DeferringMailSink();
            }

            var directory = sp.GetService<IMailboxAgentDirectory>();
            var provisioner = sp.GetService<IGcProvisioner>();
            var writer = sp.GetService<IGcLogWriter>();
            return new InboundDeliverySink(
                pipeline,
                store,
                sp.GetService<IMailInboxRouter>() ?? (directory is not null && provisioner is not null ? new GcMailInboxRouter(directory, provisioner) : null),
                sp.GetService<IMailTriage>(),
                sp.GetService<IInboxMailPoster>() ?? (writer is not null ? new GcInboxMailPoster(writer) : null),
                sp.GetRequiredService<ILogger<InboundDeliverySink>>());
        }));
        services.Replace(ServiceDescriptor.Singleton<IMailSubmissionSink>(sp =>
        {
            var addresses = sp.GetService<IMailboxStore>();
            var ledger = sp.GetService<ISendLedger>();
            return addresses is null || ledger is null
                ? new DeferringMailSink()
                : new SubmissionDeliverySink(
                    addresses,
                    sp.GetRequiredService<IOutboundTierGate>(),
                    sp.GetRequiredService<IOutboundBackendResolver>(),
                    ledger,
                    sp.GetRequiredService<ILogger<SubmissionDeliverySink>>(),
                    sp.GetRequiredService<OutboundDispatcherHolder>().Value);
        }));
        return services;
    }
}
