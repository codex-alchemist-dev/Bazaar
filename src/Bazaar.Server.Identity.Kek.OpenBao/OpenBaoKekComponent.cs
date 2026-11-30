using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Kek.OpenBao;

/// <summary>
/// Makes <c>identity.kek_provider = openbao</c> available (doc 14). It only registers the kind; the KEK module picks it when the
/// setting asks for it, so a host that never selects OpenBao opens no connection and needs no OpenBao settings.
/// </summary>
public sealed class OpenBaoKekComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "identity-kek-openbao",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        DependsOn: ["identity-kek"],
        Provides: ["identity:kek:kind:openbao"],
        Description: "OpenBao KEK provider, which keeps the key on an OpenBao server when the identity KEK setting selects it.",
        Tags: ["identity", "secrets", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleHealth(Manifest);
        services.AddSingleton<IKekProviderRegistration>(new OpenBaoKekRegistration(configuration));
    }
}

/// <summary>The <c>openbao</c> value of <c>identity.kek_provider</c>. It reads its settings from the container's configuration.</summary>
public sealed class OpenBaoKekRegistration(IConfiguration? configuration = null) : IKekProviderRegistration
{
    public string Name => "openbao";

    public IKekProvider Create(IServiceProvider? services, KekOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var settings = configuration ?? services?.GetService<IConfiguration>()
            ?? throw new NotSupportedException("identity.kek_provider 'openbao' is opened by the host container, which reads its OpenBao settings (doc 14).");
        var openBao = OpenBaoOptions.From(key => settings[key]);
        return new OpenBaoKekProvider(openBao, () => TokenReference.Read(openBao.TokenRef));
    }
}
