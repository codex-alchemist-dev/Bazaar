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

/// <summary>
/// The setting names a module declares writable from the client Settings pane (<c>PUT /settings/{key}</c>, PROPOSED). A separate
/// declaration from <see cref="IClientVisibleSettings"/>: a key must be declared in both to be written, and the default is not
/// writable (fail closed). Stopgap until <c>SettingDefinition</c> in module.settings gets a <c>ClientWritable</c> flag next to
/// <c>ClientVisible</c> (owner-pending follow-up in that module's repository).
/// </summary>
public interface IClientWritableSettings
{
    /// <summary>True when <paramref name="name"/> was declared client-writable.</summary>
    bool IsWritable(string name);
}

/// <summary>The registry modules add writable names to through DI. Empty by default.</summary>
public sealed class ClientWritableSettings : IClientWritableSettings
{
    private const string _securityPrefix = "security.";

    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    /// <summary>True when the name is in the <c>security.*</c> floor area, which no client may write.</summary>
    public static bool IsSecurityName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.StartsWith(_securityPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Declares names writable. A <c>security.*</c> name throws: floors are never written from a client.</summary>
    public void Declare(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        lock (_names)
        {
            foreach (var name in names)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
                if (IsSecurityName(name))
                {
                    throw new ArgumentException($"'{name}' is a security setting and cannot be declared client-writable.", nameof(names));
                }

                _names.Add(name);
            }
        }
    }

    public bool IsWritable(string name)
    {
        lock (_names)
        {
            return _names.Contains(name);
        }
    }
}

public static class ClientWritableSettingsServiceCollectionExtensions
{
    /// <summary>Declares setting names the client Settings pane may write (they must also be declared visible). Call from the module or component that owns the keys.</summary>
    public static IServiceCollection AddClientWritableSettings(this IServiceCollection services, params string[] names)
    {
        ArgumentNullException.ThrowIfNull(services);
        var registry = services.FirstOrDefault(d => d.ServiceType == typeof(ClientWritableSettings))?.ImplementationInstance as ClientWritableSettings;
        if (registry is null)
        {
            registry = new ClientWritableSettings();
            services.AddSingleton(registry);
            services.AddSingleton<IClientWritableSettings>(registry);
        }

        registry.Declare(names);
        return services;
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
