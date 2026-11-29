namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// Chooses and opens the host KEK provider from <c>identity.kek_provider</c> (doc 14). The neutral module owns only the <c>file</c>
/// kind. Every other kind (<c>dpapi</c>, <c>tpm</c>, <c>openbao</c>) is a provider module that registers an
/// <see cref="IKekProviderRegistration"/>, and the configured name is resolved against the registered set. A name that no module
/// registered fails here, naming the module to install. Nothing falls back to another provider.
/// </summary>
public static class KekProviderFactory
{
    /// <summary>The setting's allowed values, as documented in doc 14.</summary>
    public static IReadOnlyList<string> AllowedKinds { get; } = ["dpapi", "file", "tpm", "openbao"];

    /// <summary>The platform default: <c>dpapi</c> on Windows, <c>file</c> elsewhere.</summary>
    public static string DefaultKind => OperatingSystem.IsWindows() ? "dpapi" : "file";

    /// <summary>
    /// The key file for a kind, under <paramref name="dataRoot"/>. Each kind has its own file, so the source and target of a switch
    /// coexist while the re-wrap runs. <c>file</c> keeps the historical <c>keys/kek.bin</c>.
    /// </summary>
    public static string KeyPathFor(string kind, string dataRoot) => kind switch
    {
        "file" => Path.Combine(dataRoot, "keys", "kek.bin"),
        "dpapi" => Path.Combine(dataRoot, "keys", "kek-dpapi.bin"),
        "tpm" => Path.Combine(dataRoot, "keys", "kek-tpm.bin"),
        _ => throw new ArgumentException($"No key file is defined for identity.kek_provider '{kind}'.", nameof(kind)),
    };

    /// <summary>Opens a provider that must already exist (the re-wrap source). It never creates a key.</summary>
    /// <exception cref="FileNotFoundException">The key file for the kind is absent.</exception>
    public static IKekProvider OpenExisting(string kind, string dataRoot, IEnumerable<IKekProviderRegistration> registrations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var chosen = NormaliseKind(kind);
        if (chosen is "openbao" || !File.Exists(KeyPathFor(chosen, dataRoot)))
            throw new FileNotFoundException($"No existing KEK file for identity.kek_provider '{chosen}'.", KeyPathFor(chosen, dataRoot));
        return Create(chosen, dataRoot, KekOpenMode.OpenExisting, registrations);
    }

    /// <summary>The kind the setting selects: lower case, with the platform default for a blank value.</summary>
    public static string NormaliseKind(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? DefaultKind : kind.Trim().ToLowerInvariant();

    /// <summary>
    /// Opens the provider for <paramref name="kind"/> (null or blank means the platform default) with its key file under
    /// <paramref name="keyRoot"/>. <paramref name="mode"/> decides whether a missing key is created. A provider module's registration
    /// is found in <paramref name="registrations"/>; <paramref name="services"/> is passed to it (null for the static callers).
    /// </summary>
    /// <param name="tpmPcrs">The PCR list for a <c>tpm</c> KEK; null means the module default.</param>
    /// <exception cref="KekMissingException">The key is missing or empty and <paramref name="mode"/> is <see cref="KekOpenMode.OpenExisting"/>.</exception>
    /// <exception cref="InvalidOperationException">The provider module for the kind is not installed on this host.</exception>
    public static IKekProvider Create(
        string? kind,
        string keyRoot,
        KekOpenMode mode,
        IEnumerable<IKekProviderRegistration> registrations,
        IServiceProvider? services = null,
        string? tpmPcrs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyRoot);
        ArgumentNullException.ThrowIfNull(registrations);
        var chosen = NormaliseKind(kind);
        if (!AllowedKinds.Contains(chosen))
            throw new ArgumentException($"identity.kek_provider '{kind}' is not one of: {string.Join(", ", AllowedKinds)}.", nameof(kind));

        if (chosen == "file")
            return FileKekProvider.Open(KeyPathFor(chosen, keyRoot), mode);

        var registration = Resolve(chosen, registrations);
        // A provider module may own its key location; only the built-in dpapi and tpm kinds have a path defined here.
        var keyPath = chosen is "dpapi" or "tpm" ? KeyPathFor(chosen, keyRoot) : string.Empty;
        return registration.Create(services, new KekOptions(keyRoot, keyPath, mode == KekOpenMode.CreateIfMissing, tpmPcrs));
    }

    /// <summary>
    /// Finds the registration for a non-file kind. A kind with no registration fails with the module to install (doc 14); it never
    /// falls back to another provider.
    /// </summary>
    /// <exception cref="InvalidOperationException">No registration is installed for <paramref name="kind"/>.</exception>
    public static IKekProviderRegistration Resolve(string kind, IEnumerable<IKekProviderRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        var found = registrations.FirstOrDefault(r => string.Equals(r.Name, kind, StringComparison.Ordinal));
        return found ?? throw new InvalidOperationException(
            $"identity.kek_provider '{kind}' needs the identity-kek-{kind} module, which is not installed on this host. It is not replaced by another provider (doc 14).");
    }

    /// <summary>
    /// Opens the provider like <see cref="Create"/>, except that the <c>file</c> kind seals its key file with <paramref name="keyring"/>
    /// where it is usable (doc 61 Q2) and otherwise keeps the protected file with an audited warning. The other kinds are unchanged.
    /// </summary>
    public static async ValueTask<IKekProvider> CreateAsync(
        string? kind,
        string dataRoot,
        IKekKeyring? keyring,
        KekKeyringMode mode,
        IKekCustodyAuditSink audit,
        IEnumerable<IKekProviderRegistration> registrations,
        IServiceProvider? services = null,
        TimeProvider? time = null,
        IKekWrapVerifier? wrapVerifier = null,
        KekOpenMode openMode = KekOpenMode.CreateIfMissing,
        string? tpmPcrs = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var chosen = NormaliseKind(kind);
        if (chosen != "file")
            return Create(kind, dataRoot, openMode, registrations, services, tpmPcrs);

        return await FileKekProvider.OpenAsync(KeyPathFor(chosen, dataRoot), keyring, mode, audit, time, wrapVerifier, openMode: openMode, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Parses <c>Bazaar:Identity:KekKeyring</c>: blank or <c>auto</c> is <see cref="KekKeyringMode.Auto"/>, <c>required</c> tightens it. Anything else fails.</summary>
    public static KekKeyringMode ParseKeyringMode(string? value) =>
        (value?.Trim().ToLowerInvariant()) switch
        {
            null or "" or "auto" => KekKeyringMode.Auto,
            "required" => KekKeyringMode.Required,
            _ => throw new ArgumentException($"Bazaar:Identity:KekKeyring '{value}' is not one of: auto, required (doc 61 Q2).", nameof(value)),
        };
}
