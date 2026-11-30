using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Bazaar.Client.DefaultApp.Windows;

/// <summary>The real registry, under <c>HKEY_CURRENT_USER</c> only. The only file of this module that calls the Windows registry.</summary>
[SupportedOSPlatform("windows")]
public sealed class CurrentUserRegistryStore : IRegistryStore
{
    /// <inheritdoc />
    public void SetValue(string keyPath, string name, string data)
    {
        using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
        key.SetValue(name, data, RegistryValueKind.String);
    }

    /// <inheritdoc />
    public string? GetValue(string keyPath, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: false);
        return key?.GetValue(name) as string;
    }

    /// <inheritdoc />
    public void DeleteKeyTree(string keyPath) => Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);

    /// <inheritdoc />
    public void DeleteValue(string keyPath, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}
