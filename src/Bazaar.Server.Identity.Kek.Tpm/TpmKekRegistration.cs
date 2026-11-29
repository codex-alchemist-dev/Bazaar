namespace Bazaar.Server.Identity.Kek.Tpm;

/// <summary>The <c>tpm</c> value of <c>identity.kek_provider</c> (doc 14). An explicit Linux opt-in; it fails closed and never falls back.</summary>
public sealed class TpmKekRegistration : IKekProviderRegistration
{
    private readonly TpmKekOptions _defaults;

    /// <param name="defaults">Command runner and systemd choice; tests inject a fake runner here. The PCR list comes from the open call when set.</param>
    public TpmKekRegistration(TpmKekOptions? defaults = null) => _defaults = defaults ?? new TpmKekOptions();

    public string Name => "tpm";

    public IKekProvider Create(IServiceProvider? services, KekOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("identity.kek_provider 'tpm' is a Linux option (doc 14). Use 'dpapi' on Windows.");
        var tpm = _defaults with { Pcrs = options.TpmPcrs ?? _defaults.Pcrs };
        return OpenTpm(options.KeyPath, tpm);
    }

    private static TpmKekProvider OpenTpm(string keyPath, TpmKekOptions options)
    {
        // Doc 14 (DECIDED 2026-11-19): systemd-creds where systemd is present, direct tpm2-tools only on hosts without it.
        var runner = options.Runner ?? new ProcessTpmToolRunner();
        var systemd = options.SystemdPresent ?? Directory.Exists("/run/systemd/system");
        ITpmKeySealer sealer = systemd ? new SystemdCredsSealer(runner, options.Pcrs) : new Tpm2ToolsSealer(runner);
        return TpmKekProvider.Open(keyPath, sealer, TpmKekProvider.ProbeCustodyClass(runner));
    }
}
