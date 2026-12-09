using Bazaar.Contracts.Wire;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.UpdateFeed;

/// <summary>
/// The company server's client update feed (docs/design/37 sections 4b and 4e, PROPOSED): it archives a complete client build, signs it
/// through the update-feed signer and serves it read-only. Off by default. With no signer registered a publish is refused, and with no feed
/// folder (<c>Bazaar:UpdateFeed:Path</c>, else <c>Bazaar:Host:DataRoot</c>/update-feed) no route is mapped.
/// </summary>
public sealed class UpdateFeedComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition => UpdateFeedManifest.Value;

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        var path = configuration["Bazaar:UpdateFeed:Path"] is { Length: > 0 } p ? p
            : configuration["Bazaar:Host:DataRoot"] is { Length: > 0 } root ? Path.Combine(root, "update-feed") : null;
        if (path is not null)
        {
            services.TryAddSingleton(new UpdateFeedLayout(path));
        }

        services.AddSingleton<IModuleHealth>(sp => new UpdateFeedHealth(ManifestDefinition, sp.GetService<UpdateFeedLayout>(), sp.GetService<IUpdateFeedSigner>() is not null));
        var min = configuration["Bazaar:UpdateFeed:MinProtocol"] is { Length: > 0 } a ? a : $"{WireProtocol.Major}.0";
        var max = configuration["Bazaar:UpdateFeed:MaxProtocol"] is { Length: > 0 } b ? b : $"{WireProtocol.Major}.{WireProtocol.Minor}";
        var schema = configuration["Bazaar:UpdateFeed:SchemaVersion"] is { Length: > 0 } c ? c : "1";
        services.TryAddSingleton<IUpdateFeedPublisher>(sp =>
            sp.GetService<UpdateFeedLayout>() is { } layout
                ? new UpdateFeedPublisher(layout, sp.GetService<IUpdateFeedSigner>() ?? new RefusingSigner(), min, max, schema,
                    sp.GetService<Bazaar.Release.Sbom.IReleaseSbomAttester>(), sp.GetService<Bazaar.Release.Sbom.ISignedSbomStore>())
                : new RefusingPublisher());
    }
}

internal sealed class RefusingSigner : IUpdateFeedSigner
{
    public Task<UpdateFeedSignature> SignAsync(ReadOnlyMemory<byte> digest, CancellationToken ct = default) =>
        throw new UpdateFeedSigningException("no update-feed signer is registered");
}

internal sealed class RefusingPublisher : IUpdateFeedPublisher
{
    public Task<UpdateFeedPublishResult> PublishAsync(UpdateFeedPublishRequest request, CancellationToken ct = default) =>
        Task.FromResult(new UpdateFeedPublishResult(false, "no update feed folder is configured"));
}

internal sealed class UpdateFeedHealth(ComponentManifest manifest, UpdateFeedLayout? layout, bool hasSigner) : IModuleHealth
{
    public string ModuleId => manifest.Id;

    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } =
        [.. manifest.Soft.Select(d => new DependencyDeclaration(d, DependencyKind.Soft))];

    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct) => ValueTask.FromResult(
        layout is null ? new HealthResult(HealthStatus.Warn, "no feed folder configured; no route is served", new Dictionary<string, string>())
        : !hasSigner ? new HealthResult(HealthStatus.Warn, "no signer registered; publishing is refused", new Dictionary<string, string>())
        : new HealthResult(HealthStatus.Pass, "feed folder and signer configured", new Dictionary<string, string>()));

    public ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct) =>
        ValueTask.FromResult(SelfTestResult.NotImplemented("no self-test yet"));
}
