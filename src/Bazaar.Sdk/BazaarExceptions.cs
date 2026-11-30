using Bazaar.Contracts.Wire;

namespace Bazaar.Sdk;

/// <summary>The server answered a request with an <c>err</c> frame.</summary>
public sealed class BazaarRequestException(WireError error) : Exception($"{error.Code}: {error.Message}")
{
    /// <summary>The error the server sent. Codes the SDK does not know are passed through (see <see cref="WireErrorCodes"/>).</summary>
    public WireError Error { get; } = error;
}

/// <summary>The connection closed or could not be opened, so the request or handshake cannot finish.</summary>
public sealed class BazaarConnectionException(string message, int? closeCode, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The WebSocket close code, or null when the connection dropped without one. See <see cref="WireCloseCodes"/>.</summary>
    public int? CloseCode { get; } = closeCode;
}

/// <summary>The server and this client share no protocol version (<c>welcome.upgradeRequired</c>). The caller must upgrade the SDK.</summary>
public sealed class BazaarUpgradeRequiredException(string? minimumBuild)
    : Exception(minimumBuild is null ? "The server needs a newer client." : $"The server needs a client build of at least {minimumBuild}.")
{
    /// <summary>The lowest client build the server accepts, when it said.</summary>
    public string? MinimumBuild { get; } = minimumBuild;
}
