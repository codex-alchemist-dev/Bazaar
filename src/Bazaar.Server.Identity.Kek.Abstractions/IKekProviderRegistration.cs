namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// One installed <c>identity.kek_provider</c> kind (doc 14). Each provider module (<c>Bazaar.Server.Identity.Kek.Dpapi</c>,
/// <c>.Tpm</c>, <c>.OpenBao</c>) registers one of these. The neutral KEK module resolves the configured name against the
/// registered set and never references a provider module. A name with no registration fails at start; it never falls back.
/// </summary>
public interface IKekProviderRegistration
{
    /// <summary>The setting value this registration answers to, lower case (for example <c>dpapi</c>).</summary>
    string Name { get; }

    /// <summary>
    /// Opens the provider. <paramref name="services"/> is null when the caller has no container (the static open used by the
    /// volume and setup commands); a provider that needs configuration then throws rather than guessing.
    /// </summary>
    IKekProvider Create(IServiceProvider? services, KekOptions options);
}
