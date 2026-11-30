using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Settings;

/// <summary>
/// The setting names a module declares visible to the client Settings pane (<c>GET /settings</c>). Fail closed: a name that no module
/// declared is never returned, definition or value. Stopgap until <c>SettingDefinition</c> in module.settings gets a
/// <c>ClientVisible</c> flag (follow-up).
/// </summary>
public interface IClientVisibleSettings
{
    /// <summary>True when <paramref name="name"/> was declared client-visible.</summary>
    bool IsVisible(string name);
}

/// <summary>The registry modules add names to through DI. Empty by default.</summary>
public sealed class ClientVisibleSettings : IClientVisibleSettings
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    /// <summary>Declares names visible. Called while services are being composed.</summary>
    public void Declare(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        lock (_names)
        {
            foreach (var name in names)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
                _names.Add(name);
            }
        }
    }

    public bool IsVisible(string name)
    {
        lock (_names)
        {
            return _names.Contains(name);
        }
    }
}

public static class ClientVisibleSettingsServiceCollectionExtensions
{
    /// <summary>Declares setting names visible to the client Settings pane. Call from the module or component that owns the keys.</summary>
    public static IServiceCollection AddClientVisibleSettings(this IServiceCollection services, params string[] names)
    {
        ArgumentNullException.ThrowIfNull(services);
        var registry = services.FirstOrDefault(d => d.ServiceType == typeof(ClientVisibleSettings))?.ImplementationInstance as ClientVisibleSettings;
        if (registry is null)
        {
            registry = new ClientVisibleSettings();
            services.AddSingleton(registry);
            services.AddSingleton<IClientVisibleSettings>(registry);
        }

        registry.Declare(names);
        return services;
    }
}
