using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Http.Auth;

/// <summary>
/// Caller authentication for the HTTP surface (doc 02 WP10, doc 15) as a Cdax module. It registers <see cref="IHttpCallerAuthenticator"/>;
/// without it every guarded route answers 503. It needs the wire authenticator and the HTTP rate bucket at request time, and refuses
/// (never passes) when either is missing.
/// </summary>
public sealed class HttpAuthComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "http-auth",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:http-auth"],
        SoftDependsOn: ["wire", "http-rate-limiting"],
        Description: "Caller authentication for the HTTP surface: transport check, bearer token, expiry and the HTTP rate bucket. Routes of other modules are guarded through it.",
        Tags: ["auth", "security", "http"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IHttpCallerAuthenticator, HttpCallerAuthenticator>();
    }
}
