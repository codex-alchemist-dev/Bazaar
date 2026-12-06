using Cdax.Settings;

namespace Bazaar.Server.Settings;

/// <summary>
/// Bazaar's own setting scope levels on top of Cdax.Settings' built-in install, tenant and user. The catalogue keeps the
/// resolution order the old enum had: install, project, agent, tenant, user (narrower wins). Stored scope names are
/// the level names (<c>project</c>, <c>agent</c>), so persisted rows need no migration.
/// </summary>
public static class BazaarSettingScopes
{
    /// <summary>The Bazaar level name for one project. Feature assemblies that cannot reference this project build the value with <see cref="SettingScope.Parse"/> from this name.</summary>
    public const string ProjectName = "project";

    /// <summary>The Bazaar level name for one agent.</summary>
    public const string AgentName = "agent";

    /// <summary>The shared catalogue: install, project, agent, tenant, user. Pass it to every <see cref="SettingRegistry"/> and resolver call.</summary>
    public static SettingScopeCatalogue Catalogue { get; }

    /// <summary>A sub-path inside an installation or tenant, such as a project (narrower than install).</summary>
    public static SettingScope Project { get; }

    /// <summary>One agent inside its own scope (narrower than project).</summary>
    public static SettingScope Agent { get; }

    static BazaarSettingScopes()
    {
        Catalogue = Create(out var project, out var agent);
        Project = project;
        Agent = agent;
    }

    /// <summary>Creates a fresh catalogue with the Bazaar levels, for tests that need isolation.</summary>
    public static SettingScopeCatalogue CreateCatalogue() => Create(out _, out _);

    private static SettingScopeCatalogue Create(out SettingScope project, out SettingScope agent)
    {
        var catalogue = new SettingScopeCatalogue();
        project = catalogue.Register(ProjectName, SettingScope.Install);
        agent = catalogue.Register(AgentName, project);
        return catalogue;
    }
}
