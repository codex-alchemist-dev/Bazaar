using Bazaar.Degradation;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.Vault.Writes;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Playtest.Host;

/// <summary>
/// Binds the three Playtest Tier A ports that were fail-closed (docs/design/26-fun-systems.md section 7, "Playtest Tier A host binding",
/// PROPOSED): the headless host and the project hasher run through <see cref="IPlaytestGuestProvider"/>, and the note writer through the
/// Vault's page writer. Both outside services are soft. With no guest provider the host declares a profile that fails the runner's
/// check, so every run ends <see cref="PlaytestStatus.ProfileRejected"/> and nothing runs on the server. With no Vault writer a run
/// completes without a note. Each missing part shows on health as a degraded part.
/// </summary>
public sealed class PlaytestHostComponent : ICdaxModule
{
    public const string ConfigSection = "Bazaar:Playtest:Host";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "playtest-host",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["playtest"],
        Provides: ["feature:playtest-host"],
        SoftDependsOn: ["vault"],
        Description: "Runs Playtest Tier A scenarios headless in a sandbox guest, hashes the project and writes the report as a Vault note.",
        Tags: ["agents", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        AddBazaarPlaytestHost(services, ReadSettings(configuration.GetSection(ConfigSection)));
    }

    /// <summary>Replaces the fail-closed defaults of <c>AddBazaarPlaytest</c> with the guest-backed host, hasher and Vault note writer.</summary>
    public static IServiceCollection AddBazaarPlaytestHost(IServiceCollection services, PlaytestHostSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var host = (settings ?? new PlaytestHostSettings()).Validated();
        services.AddSingleton(host);
        services.AddDegradationNeed(ManifestDefinition.Id, "guest", typeof(IPlaytestGuestProvider));
        services.AddDegradationNeed(ManifestDefinition.Id, "notes", typeof(IVaultPageWriter));
        services.Replace(ServiceDescriptor.Singleton<IEngineHeadlessHost>(sp => new GuestEngineHeadlessHost(Guest(sp), sp.GetRequiredService<PlaytestHostSettings>())));
        services.Replace(ServiceDescriptor.Singleton<IProjectHasher>(sp => new GuestProjectHasher(Guest(sp), sp.GetRequiredService<PlaytestHostSettings>())));
        services.Replace(ServiceDescriptor.Singleton<IPlaytestNoteWriter>(sp =>
            sp.Missing(ManifestDefinition.Id, "notes", [typeof(IVaultPageWriter)]) is null
                ? new VaultPlaytestNoteWriter(sp.GetRequiredService<IVaultPageWriter>(), sp.GetRequiredService<PlaytestHostSettings>())
                : new SkippedNoteWriter()));
        return services;
    }

    private static IPlaytestGuestProvider Guest(IServiceProvider sp) =>
        sp.Missing(ManifestDefinition.Id, "guest", [typeof(IPlaytestGuestProvider)]) is { } degraded
            ? new UnavailableGuestProvider(degraded)
            : sp.GetRequiredService<IPlaytestGuestProvider>();

    internal static PlaytestHostSettings ReadSettings(IConfiguration section)
    {
        var d = new PlaytestHostSettings();
        var ignore = section.GetSection("HashIgnore").GetChildren().Select(c => c.Value).OfType<string>().ToArray();
        return new PlaytestHostSettings
        {
            GodotBinary = section["GodotBinary"] ?? d.GodotBinary,
            LuauBinary = section["LuauBinary"] ?? d.LuauBinary,
            ScenarioDirectory = section["ScenarioDirectory"] ?? d.ScenarioDirectory,
            MaxOutputBytes = int.TryParse(section["MaxOutputBytes"], out var o) ? o : d.MaxOutputBytes,
            HashIgnore = ignore.Length > 0 ? ignore : d.HashIgnore,
            MaxHashedFiles = int.TryParse(section["MaxHashedFiles"], out var f) ? f : d.MaxHashedFiles,
            MaxHashedBytes = long.TryParse(section["MaxHashedBytes"], out var b) ? b : d.MaxHashedBytes,
            NotePrefix = section["NotePrefix"] ?? d.NotePrefix,
        }.Validated();
    }

    /// <summary>Stands in when no sandbox guest provider is registered. Its profile fails the runner's check, so nothing starts.</summary>
    private sealed class UnavailableGuestProvider(DegradedPart part) : IPlaytestGuestProvider
    {
        public HostProfile Profile { get; } = new(NoSecrets: false, EgressDenied: false);

        public Task<IPlaytestGuest> GetGuestAsync(string buildRef, CancellationToken cancellationToken) =>
            throw new PartUnavailableException(part);
    }

    /// <summary>Stands in when the Vault writer is missing: the run completes and the note is skipped (health shows the missing writer).</summary>
    private sealed class SkippedNoteWriter : IPlaytestNoteWriter
    {
        public Task WriteNotesAsync(PlaytestNoteRequest request, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
