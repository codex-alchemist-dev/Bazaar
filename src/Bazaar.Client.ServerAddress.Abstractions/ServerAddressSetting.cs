namespace Bazaar.Client.ServerAddress.Abstractions;

/// <summary>The device-local server address a client head connects to (doc 27, Connection and sync, "Server address"). It holds no credential.</summary>
/// <param name="Url">The server's base address, for example <c>http://localhost:8080/</c> or <c>https://bazaar.example/</c>.</param>
/// <param name="KeyHashPin">The server's key-hash pin. Required for an https address; unused for loopback http.</param>
public sealed record ServerAddressSetting(string Url, string? KeyHashPin = null);

/// <summary>Reads and writes the device-local server address.</summary>
public interface IServerAddressStore
{
    /// <summary>The saved address, or null when none is saved. A damaged file reads as <see cref="ServerAddressFileDamagedException"/>.</summary>
    /// <exception cref="ServerAddressFileDamagedException">The file exists but is not valid.</exception>
    ServerAddressSetting? Load();

    /// <summary>Saves <paramref name="setting"/>, or removes the saved address when null.</summary>
    void Save(ServerAddressSetting? setting);
}

/// <summary>The saved address file exists but cannot be read as a server address.</summary>
public sealed class ServerAddressFileDamagedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ServerAddressFileDamagedException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>The outcome of choosing the server address for this process.</summary>
/// <param name="Setting">The address to use, or null when nothing is configured or the configured value is unusable.</param>
/// <param name="Refusal">Why a configured value was refused, or null. A refused value is never replaced silently.</param>
public sealed record ServerAddressResolution(ServerAddressSetting? Setting, string? Refusal);
