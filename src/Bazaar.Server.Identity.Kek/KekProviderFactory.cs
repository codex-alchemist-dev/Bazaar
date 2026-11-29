using System.Runtime.Versioning;
using Bazaar.Server.Identity.Kek.Tpm;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// Chooses and opens the host KEK provider from <c>identity.kek_provider</c> (doc 14). The default is <c>dpapi</c> on a Windows
/// host and <c>file</c> elsewhere. <c>tpm</c> is an explicit Linux opt-in and fails closed. An unknown value, <c>openbao</c> (not built yet) or <c>dpapi</c> off Windows fails here, never
/// falls back to another provider.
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
    public static IKekProvider OpenExisting(string kind, string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var chosen = NormaliseKind(kind);
        if (chosen is "openbao" || !File.Exists(KeyPathFor(chosen, dataRoot)))
            throw new FileNotFoundException($"No existing KEK file for identity.kek_provider '{chosen}'.", KeyPathFor(chosen, dataRoot));
        return Create(chosen, dataRoot, KekOpenMode.OpenExisting);
    }

    /// <summary>The kind the setting selects: lower case, with the platform default for a blank value.</summary>
    public static string NormaliseKind(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? DefaultKind : kind.Trim().ToLowerInvariant();

    /// <summary>
    /// Opens the provider for <paramref name="kind"/> (null or blank means the platform default) with its key file under
    /// <paramref name="keyRoot"/>. <paramref name="mode"/> decides whether a missing key is created.
    /// </summary>
    /// <exception cref="KekMissingException">The key is missing or empty and <paramref name="mode"/> is <see cref="KekOpenMode.OpenExisting"/>.</exception>
    public static IKekProvider Create(string? kind, string keyRoot, KekOpenMode mode = KekOpenMode.CreateIfMissing)
        => Create(kind, keyRoot, mode, tpm: null);

    /// <summary>Opens the provider for <paramref name="kind"/>, creating a missing key, with <paramref name="tpm"/> tuning the <c>tpm</c> provider.</summary>
    public static IKekProvider Create(string? kind, string keyRoot, TpmKekOptions tpm)
        => Create(kind, keyRoot, KekOpenMode.CreateIfMissing, tpm);

    private static IKekProvider Create(string? kind, string keyRoot, KekOpenMode mode, TpmKekOptions? tpm)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyRoot);
        var chosen = NormaliseKind(kind);
        var keyPath = chosen is "file" or "dpapi" or "tpm" ? KeyPathFor(chosen, keyRoot) : string.Empty;

        switch (chosen)
        {
            case "file":
                return FileKekProvider.Open(keyPath, mode);
            case "dpapi":
                if (!OperatingSystem.IsWindows())
                    throw new PlatformNotSupportedException("identity.kek_provider 'dpapi' needs a Windows host. Use 'file' on this host (doc 14).");
                return CreateDpapi(keyPath, mode);
            case "tpm":
                if (!OperatingSystem.IsLinux())
                    throw new PlatformNotSupportedException("identity.kek_provider 'tpm' is a Linux option (doc 14). Use 'dpapi' on Windows.");
                return OpenTpm(keyPath, tpm ?? new TpmKekOptions());
            case "openbao":
                throw new NotSupportedException("identity.kek_provider 'openbao' needs the identity-kek-openbao module to be loaded (doc 14).");
            default:
                throw new ArgumentException(
                    $"identity.kek_provider '{kind}' is not one of: {string.Join(", ", AllowedKinds)}.", nameof(kind));
        }
    }

    private static TpmKekProvider OpenTpm(string keyPath, TpmKekOptions options)
    {
        // Doc 14 (DECIDED 2026-11-19): systemd-creds where systemd is present, direct tpm2-tools only on hosts without it.
        var runner = options.Runner ?? new ProcessTpmToolRunner();
        var systemd = options.SystemdPresent ?? Directory.Exists("/run/systemd/system");
        ITpmKeySealer sealer = systemd ? new SystemdCredsSealer(runner, options.Pcrs) : new Tpm2ToolsSealer(runner);
        return TpmKekProvider.Open(keyPath, sealer, TpmKekProvider.ProbeCustodyClass(runner));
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
        TimeProvider? time = null,
        IKekWrapVerifier? wrapVerifier = null,
        KekOpenMode openMode = KekOpenMode.CreateIfMissing,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var chosen = NormaliseKind(kind);
        if (chosen != "file")
            return Create(kind, dataRoot, openMode);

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

    /// <summary>The OS keyring for the <c>file</c> provider: DPAPI on Windows, the Secret Service (libsecret) on Linux, none elsewhere.</summary>
    /// <param name="secretToolPath">Absolute path of <c>secret-tool</c> on Linux; null uses the standard system locations (never <c>PATH</c>).</param>
    public static IKekKeyring? DefaultKeyring(string? secretToolPath = null)
    {
        if (OperatingSystem.IsWindows())
            return KeyProtectorKekKeyring.ForDpapi();
        if (OperatingSystem.IsLinux())
            return new Bazaar.Secrets.Keyring.SecretServiceKekKeyring(new Bazaar.Secrets.Keyring.ProcessSecretToolRunner(secretToolPath));
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static DpapiKekProvider CreateDpapi(string keyPath, KekOpenMode mode) => DpapiKekProvider.Open(keyPath, new DpapiKeyProtector(), mode);
}
