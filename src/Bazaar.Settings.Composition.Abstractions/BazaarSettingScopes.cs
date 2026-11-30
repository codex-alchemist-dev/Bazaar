using Cdax.Settings;

namespace Bazaar.Server.Settings;

/// <summary>
/// The setting scope levels Bazaar adds to Cdax.Settings' built-in <c>install</c>, <c>tenant</c> and <c>user</c> levels
/// (docs/design/02, Settings): a <c>project</c> level under the install and an <c>agent</c> level under the project. A
/// key declared at one of these levels names it with <c>BazaarSettingScopes.Project</c> or <c>BazaarSettingScopes.Agent</c>;
/// the host builds its registry with <see cref="Catalogue"/> so the levels are registered and ordered.
/// </summary>
public static class BazaarSettingScopes
{
    /// <summary>A project. The scope id names the project.</summary>
    public static SettingScope Project { get; } = SettingScope.Parse("project");

    /// <summary>One agent. The scope id names the agent. Narrower than a project.</summary>
    public static SettingScope Agent { get; } = SettingScope.Parse("agent");

    /// <summary>A new catalogue ordered install, tenant, project, agent, user. Each call returns a fresh instance.</summary>
    public static SettingScopeCatalogue CreateCatalogue()
    {
        var catalogue = new SettingScopeCatalogue();
        catalogue.Register(Project.Name, SettingScope.Tenant);
        catalogue.Register(Agent.Name, Project);
        return catalogue;
    }

    /// <summary>The shared catalogue the host registry uses. Treat as read-only after start-up.</summary>
    public static SettingScopeCatalogue Catalogue { get; } = CreateCatalogue();
}
