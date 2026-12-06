using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Audit;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// The KEK module (doc 14, <c>identity.kek_provider</c>). It registers <see cref="IKekProvider"/> through the kernel, so the host
/// and every consumer depend only on the abstractions. The provider kind is read from <c>Bazaar:Identity:KekProvider</c>
/// (environment <c>BAZAAR__IDENTITY__KEKPROVIDER</c>); it is host configuration because the KEK must open before the database.
/// The key file is under <c>Bazaar:Host:BootRoot</c> when that is set (doc 63: open only, never created at start), otherwise
/// under <c>Bazaar:Host:DataRoot</c>.
/// </summary>
public sealed class KekComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-kek",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: [],
        Provides: ["identity:kek:provider", "identity:dek:service", "secrets:kek"],
        Description: "Key encryption key (KEK) module: the provider interface that seals the data encryption keys for identity and secrets.",
        Tags: ["identity", "secrets"]);

    /// <summary>The configuration key holding <c>identity.kek_provider</c>.</summary>
    public const string KekProviderKey = "Bazaar:Identity:KekProvider";

    /// <summary>The configuration key holding the data root.</summary>
    /// <summary>The configuration key holding the PCR list that binds a <c>tpm</c> KEK (default <c>7</c>).</summary>
    public const string TpmPcrsKey = "Bazaar:Identity:TpmPcrs";

    public const string DataRootKey = "Bazaar:Host:DataRoot";

    /// <summary>The configuration key holding the boot root (doc 63 section 2): the plain folder that holds the KEK file.</summary>
    public const string BootRootKey = "Bazaar:Host:BootRoot";

    /// <summary>The configuration key holding the keyring mode for the <c>file</c> provider (doc 61 Q2): <c>auto</c> (default) or <c>required</c>.</summary>
    public const string KekKeyringKey = "Bazaar:Identity:KekKeyring";

    /// <summary>The configuration key holding the absolute path of <c>secret-tool</c> (Linux); blank uses the standard system locations, never <c>PATH</c>.</summary>
    public const string SecretToolPathKey = "Bazaar:Identity:SecretToolPath";

    /// <summary>The configuration key holding the longest the host waits for the KEK to open, in seconds (1 to 600; default 90).</summary>
    public const string OpenTimeoutSecondsKey = "Bazaar:Identity:KekOpenTimeoutSeconds";

    private const int _defaultOpenTimeoutSeconds = 90;

    private const string _fileKind = "file";

    public ComponentManifest Manifest => ManifestDefinition;

    /// <summary>
    /// Opens the existing KEK under <c>Bazaar:Host:BootRoot</c> and never creates one (doc 63 section 5). For the volume unit,
    /// which has no legacy data-root fallback.
    /// </summary>
    /// <exception cref="KekMissingException">The key file is missing or empty.</exception>
    public static IKekProvider OpenExisting(IConfiguration configuration, IEnumerable<IKekProviderRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var bootRoot = configuration[BootRootKey];
        if (string.IsNullOrWhiteSpace(bootRoot))
            throw new InvalidOperationException($"{BootRootKey} is required to open the KEK.");

        return KekProviderFactory.Create(configuration[KekProviderKey], bootRoot, KekOpenMode.OpenExisting, registrations);
    }

    /// <summary>
    /// Opens the KEK under <c>Bazaar:Host:BootRoot</c> and creates it when absent. Only setup (<c>storage init</c>) and the
    /// restore wizard call this; the host and the volume unit use <see cref="OpenExisting"/>.
    /// </summary>
    public static IKekProvider OpenOrCreate(IConfiguration configuration, IEnumerable<IKekProviderRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var bootRoot = configuration[BootRootKey];
        if (string.IsNullOrWhiteSpace(bootRoot))
            throw new InvalidOperationException($"{BootRootKey} is required to create the KEK.");

        return KekProviderFactory.Create(configuration[KekProviderKey], bootRoot, KekOpenMode.CreateIfMissing, registrations);
    }

    /// <summary>The development opt-out of doc 63 section 8 (<c>Bazaar:Host:DataVolume:DevOptOut</c> in a Development environment). Mirrors the rule in the data volume module, which this module cannot reference.</summary>
    private static bool IsDevOptOut(IConfiguration configuration) =>
        bool.TryParse(configuration["Bazaar:Host:DataVolume:DevOptOut"], out var optOut) && optOut
        && string.Equals(Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase);

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IKekProvider>(sp =>
        {
            var kind = KekProviderFactory.NormaliseKind(configuration[KekProviderKey]);
            var registrations = sp.GetServices<IKekProviderRegistration>().ToList();
            var bootRoot = configuration[BootRootKey];
            // A normal start never creates a KEK (doc 63 section 5). Without a boot root only the audited development opt-out
            // (doc 63 section 8: Development environment plus the explicit key) keeps the data-root key, created on first run.
            if (string.IsNullOrWhiteSpace(bootRoot) && !IsDevOptOut(configuration))
                throw new KekMissingException($"{BootRootKey} is not set and the development opt-out is off. The host never creates a KEK at start (data_volume_not_initialised).");
            var root = !string.IsNullOrWhiteSpace(bootRoot)
                ? bootRoot
                : configuration[DataRootKey]
                    ?? throw new InvalidOperationException($"{BootRootKey} or {DataRootKey} is required to open the KEK.");
            // With a boot root the install follows doc 63: the key lives outside the encrypted data root and the host only
            // opens it. The development opt-out keeps a data-root key.
            var openMode = string.IsNullOrWhiteSpace(bootRoot) ? KekOpenMode.CreateIfMissing : KekOpenMode.OpenExisting;
            // Only the file kind has custody events and a keyring; the other kinds need neither registered.
            if (kind != _fileKind)
            {
                // The configured PCR list applies to installs without a boot root; a boot-root install keeps the module default (doc 63).
                var pcrs = string.IsNullOrWhiteSpace(bootRoot) ? configuration[TpmPcrsKey] ?? "7" : null;
                return KekProviderFactory.Create(kind, root, openMode, registrations, sp, pcrs);
            }

            // The host only opens an existing key: a missing one is refused before anything else is needed (no sink, no folder).
            if (openMode == KekOpenMode.OpenExisting)
            {
                var existing = new FileInfo(KekProviderFactory.KeyPathFor(kind, root));
                if (!existing.Exists || existing.Length == 0)
                    throw new KekMissingException(
                        $"No KEK at '{existing.FullName}'. The host does not create one at start. Mount the boot root, restore the key, or run setup (doc 63).");
            }

            var mode = KekProviderFactory.ParseKeyringMode(configuration[KekKeyringKey]);
            // A host or test may register its own keyring; otherwise the OS default. There is no default audit sink: a KEK open that
            // may need to record a fallback or migration must have one (doc 48 section 5).
            var keyring = sp.GetService<IKekKeyring>();
            // doc 48 section 5: no silent default. A KEK that may record custody needs a sink; without one the start is refused.
            var audit = sp.GetService<IKekCustodyAuditSink>()
                ?? throw new InvalidOperationException(
                    "identity-kek is enabled but no IKekCustodyAuditSink is installed. Install the identity-kek-custody-audit module (doc 48 section 5).");
            var time = sp.GetService<TimeProvider>() ?? TimeProvider.System;
            var verifier = sp.GetService<IKekWrapVerifier>();
            // The KEK must open before the host runs, so this blocks, but never for ever: the open is bounded and cancelled at the open timeout.
            var openTimeout = ParseOpenTimeout(configuration[OpenTimeoutSecondsKey]);
            using var cts = new CancellationTokenSource(openTimeout);
            try
            {
                return KekProviderFactory.CreateAsync(kind, root, keyring, mode, audit, registrations, sp, time, verifier, openMode, null, cts.Token).AsTask().GetAwaiter().GetResult();
            }
            catch (OperationCanceledException ex) when (cts.IsCancellationRequested)
            {
                throw new KekKeyringException($"Opening the KEK did not finish within {openTimeout.TotalSeconds:0} s; the start is refused.", ex);
            }
        });
        services.AddHostedService<KekStartupOpener>();
        // Start-up refuses a KEK that opens none of the keys already stored (a wrong or unmounted data root). The stores come from the
        // provider project (AddBazaarIdentityKekPostgres); with none registered the check finds no stored key and passes.
        services.AddSingleton<IKekCustodyCheck>(sp => new KekCustodyCheck(
            () => sp.GetRequiredService<IKekProvider>(),
            () => [.. sp.GetServices<IKekRewrapStore>()]));
        // The ISoulDekStore comes from the provider project (AddBazaarIdentityKekPostgres); the host composes it.
        services.AddSingleton(sp => new SoulDekService(
            sp.GetRequiredService<IKekProvider>(),
            sp.GetRequiredService<ISoulDekStore>(),
            sp.GetService<IKekAuditSink>()));

        // With a host audit log present, one custody entry is written at start (doc 14). Without one the recorder does nothing.
        services.AddHostedService(sp => new KekCustodyRecorder(
            sp.GetService<IAuditLog>() is { } log ? new AuditLogKekSink(log) : null,
            configuration[KekProviderKey],
            sp.GetService<ILogger<KekCustodyRecorder>>() ?? NullLogger<KekCustodyRecorder>.Instance));
    }

    private static TimeSpan ParseOpenTimeout(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return TimeSpan.FromSeconds(_defaultOpenTimeoutSeconds);
        if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 600)
            throw new ArgumentException($"{OpenTimeoutSecondsKey} '{value}' must be a whole number of seconds from 1 to 600.", nameof(value));
        return TimeSpan.FromSeconds(seconds);
    }
}
