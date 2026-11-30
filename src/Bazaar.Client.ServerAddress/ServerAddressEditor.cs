using Bazaar.Client.ServerAddress.Abstractions;

namespace Bazaar.Client.ServerAddress;

/// <summary>
/// The model behind the Server address block of the settings pane (doc 27, Connection and sync, "Server address"). It edits the
/// device-local address file; the address applies on the next start, because clients already built keep the endpoint they were given.
/// A value from the environment wins over the file, and the block says so.
/// </summary>
public sealed class ServerAddressEditor(IServerAddressStore store, Func<string, string?> env)
{
    /// <summary>The line shown after a successful save.</summary>
    public const string SavedText = "Saved. The new address applies the next time the client starts.";

    /// <summary>The line shown after the saved address is cleared.</summary>
    public const string ClearedText = "Cleared. The client uses the server it was built for the next time it starts.";

    /// <summary>The server address text, as typed.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>The key-hash pin text, as typed. Needed for an https address.</summary>
    public string Pin { get; set; } = string.Empty;

    /// <summary>The last outcome, or null.</summary>
    public string? Status { get; private set; }

    /// <summary>Why the last save was refused, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>A line saying the environment overrides the saved address, or null when it does not.</summary>
    public string? OverrideNote =>
        string.IsNullOrWhiteSpace(env(ServerAddressStartup.UrlVariable))
            ? null
            : ServerAddressStartup.UrlVariable + " is set in the environment and wins over the saved address.";

    /// <summary>Reads the saved address into <see cref="Url"/> and <see cref="Pin"/>. A damaged file becomes <see cref="Error"/>.</summary>
    public void Load()
    {
        try
        {
            var saved = store.Load();
            Url = saved?.Url ?? string.Empty;
            Pin = saved?.KeyHashPin ?? string.Empty;
            Error = null;
        }
        catch (ServerAddressFileDamagedException ex)
        {
            Error = ex.Message;
        }
    }

    /// <summary>Checks the typed address with the endpoint's rules and saves it. A refused address is not saved.</summary>
    public bool Save()
    {
        Status = null;
        if (string.IsNullOrWhiteSpace(Url))
        {
            Error = "Enter a server address, or clear the saved one.";
            return false;
        }

        var setting = new ServerAddressSetting(Url.Trim(), string.IsNullOrWhiteSpace(Pin) ? null : Pin.Trim());
        var refusal = ServerAddressStartup.Validate(setting, out _);
        if (refusal is not null)
        {
            Error = refusal;
            return false;
        }

        store.Save(setting);
        Error = null;
        Status = SavedText;
        return true;
    }

    /// <summary>Removes the saved address.</summary>
    public void Clear()
    {
        store.Save(null);
        Url = string.Empty;
        Pin = string.Empty;
        Error = null;
        Status = ClearedText;
    }
}
