using Bazaar.Server.Modules.Health;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.StatusIncidents.Sink.FileSystem;

/// <summary>
/// The directory sink as a provider module (doc 77 section 4.2). The directory comes from configuration
/// (<c>Bazaar:StatusIncidents:Sinks:FileSystem:Directory</c>); with none set no sink is registered, so enabling the setting publishes nothing.
/// Turning it on creates a public endpoint, so the <c>statusincidents.sink.filesystem.enabled</c> row needs owner approval (doc 77 section 7.3).
/// </summary>
public sealed class FileSystemSinkComponent : ICdaxModule
{
    public const string DirectoryKey = "Bazaar:StatusIncidents:Sinks:FileSystem:Directory";

    public static readonly SettingKey<bool> Enabled = new(
        StatusSettingNames.SinkEnabled(FileSystemStatusSink.SinkId), false, SettingScope.Install, SettingRole.Operator,
        "Publish the status snapshot to a directory. Enabling or changing the destination creates a public endpoint, so it needs owner approval.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v);

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "status-sink-filesystem",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["status-incidents"],
        Provides: ["feature:status-sink-filesystem"],
        EnabledByDefault: false,
        Description: "Status page sink that writes the static snapshot to a directory any static host can serve.",
        Tags: ["status", "provider", "sink"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<ISettingContribution>(new SinkSettings());
        var directory = configuration[DirectoryKey];
        if (!string.IsNullOrWhiteSpace(directory))
        {
            services.AddSingleton<IStatusSink>(new FileSystemStatusSink(directory));
        }
    }

    private sealed class SinkSettings : ISettingContribution
    {
        public IReadOnlyList<SettingDefinition> Settings { get; } = [Enabled];
    }
}
