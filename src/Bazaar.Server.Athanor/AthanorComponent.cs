using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Athanor;

/// <summary>The Athanor editor component manifest. The host composes this project through its existing composition methods; this class declares the manifest and registers nothing.</summary>
public sealed class AthanorComponent : ICdaxModule
{
    /// <summary>The component manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "athanor",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["git", "roles"],
        EnabledByDefault: false,
        Provides: ["feature:athanor"],
        Description: "Athanor, the built-in code editor. Declares its module boundaries and host contract, which the host composes.",
        Tags: ["coding", "platform"]);

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        // Workspaces come from Bazaar:Athanor:Workspaces (empty by default, so nothing is editable until the operator names a root).
        var options = ReadOptions(configuration.GetSection(ConfigurationSection));
        services.TryAddSingleton(options);
        services.AddBazaarAthanor();
    }

    /// <summary>Reads the options by hand: the module stays trim and AOT clean, so it uses no reflection binder.</summary>
    internal static AthanorWorkspaceOptions ReadOptions(IConfigurationSection section)
    {
        var options = new AthanorWorkspaceOptions();
        foreach (var child in section.GetSection("Workspaces").GetChildren())
        {
            var entry = new EditorWorkspaceEntry
            {
                Id = child["Id"] ?? string.Empty,
                Path = child["Path"] ?? string.Empty,
                ReadOnly = bool.TryParse(child["ReadOnly"], out var readOnly) && readOnly,
            };
            if (Enum.TryParse<EditorWorkspaceKind>(child["Kind"], ignoreCase: true, out var kind))
            {
                entry.Kind = kind;
            }

            options.Workspaces.Add(entry);
        }

        options.GitRepositoriesReadOnly = bool.TryParse(section["GitRepositoriesReadOnly"], out var gitReadOnly) && gitReadOnly;
        return options;
    }

    /// <summary>The configuration section the workspaces are bound from.</summary>
    public const string ConfigurationSection = "Bazaar:Athanor";
}
