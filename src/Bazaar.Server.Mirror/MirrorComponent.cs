using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Mirror;

/// <summary>
/// The Mirror Agent module (doc 26 section 5, work package 6, server only). Settings: <c>Bazaar:Mirror:SignalKinds</c>
/// (comma list), <c>:EvidenceThreshold</c>, <c>:AllowRewriteOffers</c>, <c>:ModelSource</c> (<c>Local</c> or <c>OperatorApprovedHosted</c>).
/// </summary>
public sealed class MirrorComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "mirror",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["mirror:profile", "mirror:annotate"],
        SoftDependsOn: ["degradation"],
        Description: "Mirror Agent that reviews a Soul's own signals and can offer rewrite proposals, using a local or approved hosted model.",
        Tags: ["agents", "work-life"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton(TimeProvider.System);
        // Defaults are process-local: no cipher (every call fails, so nothing is stored unsealed) and a fail-closed store (no in-memory fallback, owner 2026-12-06). The Postgres
        // provider (Bazaar.Server.Mirror.Postgres, AddBazaarMirrorPostgres) replaces both when the host has a database and a KEK.
        services.TryAddSingleton<IMirrorCipher, UnavailableMirrorCipher>();
        services.TryAddSingleton<IMirrorStore>(sp => new UnavailableMirrorStore(MirrorDegradation.Report(sp, "store")));
        services.AddSingleton(_ => ReadOptions(configuration));
        services.AddSingleton<IMirrorService, MirrorService>();
        services.AddSingleton<IMirrorFeed, MirrorFeed>();
    }

    public static MirrorOptions ReadOptions(IConfiguration configuration)
    {
        var section = configuration.GetSection("Bazaar:Mirror");
        var defaults = new MirrorOptions();

        var kinds = defaults.SignalKinds;
        if (section["SignalKinds"] is { Length: > 0 } list)
        {
            var parsed = list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(k => Enum.TryParse<MirrorSignalKind>(k, true, out var v) ? (MirrorSignalKind?)v : null)
                .Where(k => k is not null).Select(k => k!.Value).ToHashSet();
            if (parsed.Count > 0) { kinds = parsed; }
        }

        // A bad value falls back to the safe default rather than stopping start-up.
        var threshold = int.TryParse(section["EvidenceThreshold"], out var t) && t >= 1 ? t : defaults.EvidenceThreshold;
        var rewrite = bool.TryParse(section["AllowRewriteOffers"], out var r) ? r : defaults.AllowRewriteOffers;
        var source = Enum.TryParse<MirrorModelSource>(section["ModelSource"], true, out var s) ? s : defaults.ModelSource;
        return new MirrorOptions { SignalKinds = kinds, EvidenceThreshold = threshold, AllowRewriteOffers = rewrite, ModelSource = source };
    }
}
