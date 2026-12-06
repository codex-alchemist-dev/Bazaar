using Bazaar.Client.Abstractions.Server;
using Bazaar.Client.ServerAddress.Abstractions;

namespace Bazaar.Client.ServerAddress;

/// <summary>
/// Chooses the server address for this process (doc 27, Connection and sync, "Server address"). The environment variables win over the
/// saved file. A value that is set but unusable is refused with its reason and is never replaced by another address.
/// </summary>
public static class ServerAddressStartup
{
    /// <summary>The environment variable that names the server address.</summary>
    public const string UrlVariable = "BAZAAR_SERVER_URL";

    /// <summary>The environment variable that names the server's key-hash pin.</summary>
    public const string PinVariable = "BAZAAR_SERVER_PIN";

    /// <summary>Works out what is configured, without touching <see cref="ClientServer"/>.</summary>
    public static ServerAddressResolution Resolve(IServerAddressStore store, Func<string, string?> env)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(env);

        ServerAddressSetting? setting;
        var fromEnvironment = env(UrlVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            var pin = env(PinVariable);
            setting = new ServerAddressSetting(fromEnvironment.Trim(), string.IsNullOrWhiteSpace(pin) ? null : pin.Trim());
        }
        else
        {
            try
            {
                setting = store.Load();
            }
            catch (ServerAddressFileDamagedException ex)
            {
                return new ServerAddressResolution(null, ex.Message);
            }
        }

        if (setting is null) return new ServerAddressResolution(null, null);

        var refusal = Validate(setting, out _);
        return refusal is null ? new ServerAddressResolution(setting, null) : new ServerAddressResolution(null, refusal);
    }

    /// <summary>Applies the configured address to <see cref="ClientServer"/>. Returns true when an address was applied; <paramref name="refusal"/> says why a configured one was not.</summary>
    public static bool Apply(IServerAddressStore store, Func<string, string?> env, out string? refusal)
    {
        var resolution = Resolve(store, env);
        refusal = resolution.Refusal;
        if (resolution.Setting is null) return false;

        Validate(resolution.Setting, out var endpoint);
        ClientServer.Use(endpoint!);
        return true;
    }

    /// <summary>
    /// What a head calls at startup instead of <see cref="ClientServer.ConnectToCompanyServer"/>: uses the configured address when there is one,
    /// otherwise the server this build was made for. A configured address that is refused throws, so the head never connects somewhere else.
    /// </summary>
    /// <exception cref="InvalidOperationException">A configured address is unusable, or a release build has neither one nor a company identity.</exception>
    public static void Connect(string dataDir, Func<string, string?> env)
    {
        if (Apply(new ServerAddressFile(dataDir), env, out var refusal)) return;
        if (refusal is not null) throw new InvalidOperationException(refusal);
        ClientServer.ConnectToCompanyServer();
    }

    /// <summary>The reason <paramref name="setting"/> may not be used, or null. The rules are the endpoint's: https needs a pin, plain http only on loopback.</summary>
    public static string? Validate(ServerAddressSetting setting, out ServerEndpoint? endpoint)
    {
        endpoint = null;
        if (!Uri.TryCreate(setting.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return "The server address '" + setting.Url + "' is not an http or https address.";

        var candidate = new ServerEndpoint(uri, KeyHashPin: setting.KeyHashPin);
        var refusal = candidate.RefusalReason();
        if (refusal is not null) return refusal;

        endpoint = candidate;
        return null;
    }
}
