namespace Bazaar.Client.DefaultApp.Windows;

/// <summary>One string value to write, under a key relative to HKCU.</summary>
public sealed record RegistryValueWrite(string KeyPath, string Name, string Data);

/// <summary>
/// What registration does to the registry, as data. Pure: no registry access, so the plan is unit-tested on any OS.
/// </summary>
/// <param name="Writes">Values to write, in order.</param>
/// <param name="KeysToDelete">Key trees to delete on removal.</param>
/// <param name="ValuesToDelete">Single values to delete on removal.</param>
public sealed record RegistryPlan(
    IReadOnlyList<RegistryValueWrite> Writes,
    IReadOnlyList<string> KeysToDelete,
    IReadOnlyList<(string KeyPath, string Name)> ValuesToDelete);

/// <summary>
/// The per-user registration plan (doc 28, "OS integration"): a ProgID with the URL protocol marker and the open command,
/// a capabilities key, and a <c>RegisteredApplications</c> entry so Settings can list Bazaar. It never writes
/// <c>UserChoice</c>: Windows records the user's own choice in Settings, so no default is claimed silently.
/// </summary>
public static class WindowsRegistryPlan
{
    /// <summary>The key that lists every registered application, relative to HKCU.</summary>
    public const string RegisteredApplicationsKey = @"Software\RegisteredApplications";

    /// <summary>
    /// The key where Windows records the user's own choice for a URL scheme (read only here). Written by Settings, never by this module.
    /// </summary>
    public static string UserChoiceKey(string urlScheme) =>
        @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\" + urlScheme + @"\UserChoice";

    /// <summary>The key of the ProgID under <c>Software\Classes</c>.</summary>
    public static string HandlerKey(WindowsDefaultAppSettings settings) => @"Software\Classes\" + settings.ProgId;

    /// <summary>Builds the registration plan. Validates the settings first.</summary>
    public static RegistryPlan Install(WindowsDefaultAppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        string handler = HandlerKey(settings);
        string command = $"\"{settings.ExecPath}\" \"%1\"";
        var writes = new List<RegistryValueWrite>
        {
            new(handler, string.Empty, $"URL:{settings.DisplayName} protocol"),
            new(handler, "URL Protocol", string.Empty),
            new(handler + @"\DefaultIcon", string.Empty, $"\"{settings.ExecPath}\",0"),
            new(handler + @"\shell\open\command", string.Empty, command),
            new(settings.CapabilitiesKey, "ApplicationName", settings.DisplayName),
            new(settings.CapabilitiesKey, "ApplicationDescription", $"{settings.DisplayName} client"),
            new(settings.CapabilitiesKey + @"\UrlAssociations", settings.UrlScheme, settings.ProgId),
            new(RegisteredApplicationsKey, settings.DisplayName, settings.CapabilitiesKey),
        };

        return new RegistryPlan(writes, [], []);
    }

    /// <summary>Builds the removal plan. It deletes only keys this plan writes, never <c>UserChoice</c>.</summary>
    public static RegistryPlan Uninstall(WindowsDefaultAppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        return new RegistryPlan(
            [],
            [HandlerKey(settings), settings.CapabilitiesKey],
            [(RegisteredApplicationsKey, settings.DisplayName)]);
    }
}
