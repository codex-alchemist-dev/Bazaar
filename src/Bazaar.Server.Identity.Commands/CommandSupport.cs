using Bazaar.Host.Subcommands;
using Bazaar.Server.Identity.Kek;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Identity.Commands;

/// <summary>What the identity operator commands share: option parsing and the KEK opening that the host used to do with its own provider list.</summary>
internal static class CommandSupport
{
    /// <summary>The value after <paramref name="name"/>, or null when the option is missing or last.</summary>
    public static string? Option(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>
    /// The KEK provider registrations of the loaded components: each component that provides a <c>identity:kek:kind:*</c> role registers its kind
    /// into a scratch service collection (nothing is resolved except the registrations). A kind whose component is not installed is simply absent,
    /// and the factory then refuses the configured name with its own message.
    /// </summary>
    public static IReadOnlyList<IKekProviderRegistration> KekRegistrations(IEnumerable<ICdaxModule> components, IConfiguration configuration)
    {
        var services = new ServiceCollection();
        foreach (var component in components.Where(c => c.Manifest.Provides.Any(p => p.StartsWith("identity:kek:kind:", StringComparison.Ordinal))))
        {
            component.AddServices(services, configuration);
        }

        using var provider = services.BuildServiceProvider();
        return [.. provider.GetServices<IKekProviderRegistration>()];
    }

    /// <summary>The root the KEK is under: the boot root of a split install (doc 63 section 5; a managed install keeps the key there), else the data root.</summary>
    public static string KekRoot(IConfiguration configuration) =>
        configuration[KekComponent.BootRootKey] is { Length: > 0 } boot && !string.IsNullOrWhiteSpace(boot) ? boot : configuration[KekComponent.DataRootKey] ?? string.Empty;

    /// <summary>Opens the existing configured KEK for an import. Never creates one.</summary>
    public static IKekProvider OpenConfiguredKek(HostSubcommandContext context) =>
        KekProviderFactory.Create(
            context.Configuration[KekComponent.KekProviderKey],
            KekRoot(context.Configuration),
            KekOpenMode.OpenExisting,
            KekRegistrations(context.Components, context.Configuration));
}
