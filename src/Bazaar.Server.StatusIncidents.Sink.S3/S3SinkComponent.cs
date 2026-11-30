using Bazaar.Resilience;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.StatusIncidents.Sink.S3;

/// <summary>
/// The S3-compatible sink as a provider module (doc 77 section 4.2). Configuration under <c>Bazaar:StatusIncidents:Sinks:S3</c>:
/// <c>Endpoint</c> (an https URL), <c>Bucket</c>, <c>Region</c>, <c>KeyPrefix</c>. With no endpoint or bucket no sink is registered.
/// The access key pair comes from the Identity Service as a one-publish lease. The enabled row needs owner approval.
/// </summary>
public sealed class S3SinkComponent : ICdaxModule
{
    public const string SectionName = "Bazaar:StatusIncidents:Sinks:S3";
    public const string HttpClientName = "status-s3";

    public static readonly SettingKey<bool> Enabled = new(
        StatusSettingNames.SinkEnabled(S3StatusSink.SinkId), false, SettingScope.Install, SettingRole.Operator,
        "Publish the status snapshot to an S3-compatible bucket. Enabling or changing the destination creates a public endpoint, so it needs owner approval.",
        ApprovalTier.Tier2, requiresApprovalFor: v => v);

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "status-sink-s3",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["status-incidents"],
        Provides: ["feature:status-sink-s3"],
        EnabledByDefault: false,
        Description: "Status page sink that puts the static snapshot into an S3-compatible bucket (R2, MinIO, S3).",
        Tags: ["status", "provider", "sink"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<ISettingContribution>(new SinkSettings());

        var section = configuration.GetSection(SectionName);
        var endpoint = section["Endpoint"];
        var bucket = section["Bucket"];
        if (string.IsNullOrWhiteSpace(bucket) || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return;
        }

        var options = new S3Options(uri.GetLeftPart(UriPartial.Authority), bucket, section["Region"] ?? "us-east-1", section["KeyPrefix"] ?? string.Empty);
        services.AddBazaarHttpClient(HttpClientName);
        services.AddSingleton<IS3ObjectClient>(sp =>
            new S3HttpClient(sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName), sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton<IStatusSink>(sp => new S3StatusSink(options, sp.GetRequiredService<IS3ObjectClient>(), sp.GetService<ISinkCredentialLeaser>()));
    }

    private sealed class SinkSettings : ISettingContribution
    {
        public IReadOnlyList<SettingDefinition> Settings { get; } = [Enabled];
    }
}
