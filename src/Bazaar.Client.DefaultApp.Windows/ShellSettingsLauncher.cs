using System.Diagnostics;
using System.Runtime.Versioning;

namespace Bazaar.Client.DefaultApp.Windows;

/// <summary>Opens a Windows Settings page. A seam so tests do not open Settings.</summary>
public interface IShellLauncher
{
    /// <summary>Opens one allowlisted settings URI.</summary>
    /// <exception cref="ArgumentException">The URI is not on the allowlist.</exception>
    void OpenSettingsUri(string uri);
}

/// <summary>The only settings pages this module may open. Anything else is refused, so the launcher cannot run arbitrary URIs.</summary>
public static class WindowsSettingsPages
{
    /// <summary>The Default apps page, where the user chooses Bazaar for the URL scheme.</summary>
    public const string DefaultApps = "ms-settings:defaultapps";

    /// <summary>True when the URI is on the allowlist.</summary>
    public static bool IsAllowed(string uri) => string.Equals(uri, DefaultApps, StringComparison.Ordinal);
}

/// <summary>Opens Settings through the shell, for allowlisted URIs only.</summary>
[SupportedOSPlatform("windows")]
public sealed class ShellSettingsLauncher : IShellLauncher
{
    /// <inheritdoc />
    public void OpenSettingsUri(string uri)
    {
        if (!WindowsSettingsPages.IsAllowed(uri))
        {
            throw new ArgumentException("Only the Default apps settings page may be opened.", nameof(uri));
        }

        using var process = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
    }
}
