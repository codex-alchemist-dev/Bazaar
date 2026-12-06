using Bazaar.Client.DefaultApp;

namespace Bazaar.Client.DefaultApp.Windows;

/// <summary>
/// Windows default-app registration (doc 28, "OS integration"; CLAUDE.md "Windows default apps"). It writes the per-user
/// registration from <see cref="WindowsRegistryPlan"/> and reads back what Windows reports. It never writes <c>UserChoice</c>,
/// so it never claims a silent default: until the user picks Bazaar in Settings, the result is <see cref="DefaultAppState.NotDefault"/>
/// with the one step the user has to take.
/// </summary>
public sealed class WindowsDefaultAppRegistrar : IDefaultAppRegistrar
{
    private readonly WindowsDefaultAppSettings _settings;
    private readonly IRegistryStore _store;
    private readonly IShellLauncher _launcher;

    /// <summary>Creates the registrar.</summary>
    /// <param name="settings">Validated here; unsafe values throw.</param>
    /// <param name="store">The registry, or an in-memory store in tests.</param>
    /// <param name="launcher">Opens the Default apps page when the user asks for it.</param>
    /// <exception cref="ArgumentException">The settings are unsafe or malformed.</exception>
    public WindowsDefaultAppRegistrar(WindowsDefaultAppSettings settings, IRegistryStore store, IShellLauncher launcher)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(launcher);
        settings.Validate();
        _settings = settings;
        _store = store;
        _launcher = launcher;
    }

    /// <inheritdoc />
    public Task<DefaultAppStatus> RegisterAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var plan = WindowsRegistryPlan.Install(_settings);
        try
        {
            foreach (var write in plan.Writes)
            {
                _store.SetValue(write.KeyPath, write.Name, write.Data);
            }

            foreach (var write in plan.Writes)
            {
                if (_store.GetValue(write.KeyPath, write.Name) != write.Data)
                {
                    return Task.FromResult(new DefaultAppStatus(
                        DefaultAppState.Unavailable,
                        $"Windows did not keep the registration value {write.KeyPath}\\{write.Name}.",
                        null));
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new DefaultAppStatus(DefaultAppState.Unavailable, $"Could not write the registration: {e.Message}", null));
        }

        return QueryAsync(ct);
    }

    /// <inheritdoc />
    public Task<DefaultAppStatus> QueryAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (_store.GetValue(WindowsRegistryPlan.RegisteredApplicationsKey, _settings.DisplayName) != _settings.CapabilitiesKey)
            {
                return Task.FromResult(new DefaultAppStatus(
                    DefaultAppState.NotDefault,
                    $"{_settings.DisplayName} is not registered with Windows yet.",
                    Guidance()));
            }

            string? choice = _store.GetValue(WindowsRegistryPlan.UserChoiceKey(_settings.UrlScheme), "ProgId");
            if (string.Equals(choice, _settings.ProgId, StringComparison.Ordinal))
            {
                return Task.FromResult(new DefaultAppStatus(
                    DefaultAppState.Registered,
                    $"{_settings.DisplayName} opens {_settings.UrlScheme}: links.",
                    null));
            }

            return Task.FromResult(new DefaultAppStatus(
                DefaultAppState.NotDefault,
                $"{_settings.DisplayName} is not the default for {_settings.UrlScheme}: links.",
                Guidance()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new DefaultAppStatus(DefaultAppState.Unavailable, $"Could not read the registration: {e.Message}", null));
        }
    }

    /// <inheritdoc />
    public Task<DefaultAppStatus> UnregisterAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var plan = WindowsRegistryPlan.Uninstall(_settings);
        try
        {
            foreach (var key in plan.KeysToDelete)
            {
                _store.DeleteKeyTree(key);
            }

            foreach (var (keyPath, name) in plan.ValuesToDelete)
            {
                _store.DeleteValue(keyPath, name);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new DefaultAppStatus(DefaultAppState.Unavailable, $"Could not remove the registration: {e.Message}", null));
        }

        return Task.FromResult(new DefaultAppStatus(
            DefaultAppState.NotDefault,
            $"Removed {_settings.DisplayName}'s registration. Windows keeps the default you chose in Settings.",
            $"To point {_settings.UrlScheme}: links elsewhere, open Settings, then Apps, then Default apps."));
    }

    /// <summary>Opens the Default apps page, where the user makes the choice, then reads the result back. Never sets a default itself.</summary>
    public async Task<DefaultAppStatus> OpenDefaultAppsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            _launcher.OpenSettingsUri(WindowsSettingsPages.DefaultApps);
        }
        catch (Exception e) when (e is IOException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return new DefaultAppStatus(DefaultAppState.Unavailable, $"Could not open Settings: {e.Message}", Guidance());
        }

        return await QueryAsync(ct).ConfigureAwait(false);
    }

    private string Guidance() =>
        $"Open Settings, then Apps, then Default apps, and choose {_settings.DisplayName} for the {_settings.UrlScheme}: link type. "
        + "Windows asks you to make this choice yourself, so Bazaar cannot set it.";
}
