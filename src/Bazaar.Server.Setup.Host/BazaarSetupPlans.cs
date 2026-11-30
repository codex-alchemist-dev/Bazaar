using Bazaar.Setup.Naming;
using Cdax.Setup;

namespace Bazaar.Server.Setup.Host;

/// <summary>
/// Loads a setup plan with Bazaar's naming, for the host's own setup commands. The host composes setup through this component and never
/// names <c>Bazaar.Setup.Naming</c> directly.
/// </summary>
public static class BazaarSetupPlans
{
    /// <summary>Loads a plan file's text with the Bazaar naming object and the registry setting catalogue.</summary>
    public static SetupLoadResult Load(string json) =>
        SetupPlanLoader.Load(json, RegistrySetupSettingCatalog.Known, BazaarSetupNaming.Options);
}
