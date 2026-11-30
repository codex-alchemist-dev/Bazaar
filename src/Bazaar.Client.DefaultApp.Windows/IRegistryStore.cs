namespace Bazaar.Client.DefaultApp.Windows;

/// <summary>
/// The registry seam. Every path is relative to <c>HKEY_CURRENT_USER</c>. The Windows implementation is
/// <see cref="CurrentUserRegistryStore"/>; tests use an in-memory store, so the registration plan runs on any OS.
/// </summary>
public interface IRegistryStore
{
    /// <summary>Creates the key when needed and writes a string value.</summary>
    void SetValue(string keyPath, string name, string data);

    /// <summary>Reads a string value, or null when the key or the value is missing.</summary>
    string? GetValue(string keyPath, string name);

    /// <summary>Deletes a key and everything under it. Missing keys are not an error.</summary>
    void DeleteKeyTree(string keyPath);

    /// <summary>Deletes one value. A missing value is not an error.</summary>
    void DeleteValue(string keyPath, string name);
}
