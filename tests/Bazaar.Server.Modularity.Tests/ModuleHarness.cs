using Bazaar.Server.Blobs;
using Bazaar.Server.Host.Composition;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Modularity.Tests;

/// <summary>
/// Composes Cdax.Core with a chosen set of server modules and checks that the result starts and stops
/// (docs/design/BAZAAR-COMPONENTS.md section 4.3). A module that needs another module without a hard edge must degrade: it
/// registers, builds, starts and stops, and answers "unavailable" for the part that needs the missing module.
/// </summary>
internal static class ModuleHarness
{
    /// <summary>
    /// The storage a module needs in order to start, supplied by the harness and not by composing another module. Two modules fail
    /// closed on purpose when their storage is absent, and that behaviour must not change (they are product rules, not harness bugs):
    /// <c>blobs</c> (BlobStoreProviderCheck throws at startup when no IBlobStore provider is registered) and <c>agent-safety</c>
    /// (KillSwitchStartupGate refuses to start agents when the stored kill switch state cannot be read, and without a database the
    /// default store is the unavailable one). A provider is not a hard dependency of either module (doc 4.3), so each gets the
    /// smallest real provider: the filesystem blob store under the temp data root and the in-memory kill switch state store.
    /// The module's own hard-dependency rule is still tested, because no other module is composed.
    /// </summary>
    private static readonly (string ModuleId, Action<IServiceCollection, IConfiguration, string> Register)[] _providerExtras =
    [
        ("blobs", static (services, configuration, root) =>
        {
            ((IConfigurationRoot)configuration)["Bazaar:Http:BlobRoot"] = Path.Combine(root, "blobs");
            services.AddBazaarBlobFileSystem(configuration);
        }),
        ("agent-safety", static (services, _, _) =>
            services.AddSingleton<Bazaar.Server.Security.KillSwitch.IKillSwitchStateStore, Bazaar.Server.Security.KillSwitch.InMemoryKillSwitchStateStore>()),
    ];

    /// <summary>Every module the server host ships.</summary>
    internal static IReadOnlyList<ICdaxModule> All => HostComponents.All;

    /// <summary>The module with <paramref name="id"/> plus every module it reaches through hard edges, in no particular order.</summary>
    internal static IReadOnlyList<ICdaxModule> HardClosure(string id)
    {
        var byId = All.ToDictionary(m => m.Manifest.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>([id]);
        while (stack.Count > 0)
        {
            var next = stack.Pop();
            if (!seen.Add(next))
            {
                continue;
            }

            // Fail closed by design (doc 48 section 5): identity-kek refuses to start without its custody audit sink, and that sink
            // cannot be a hard dependency of it because the sink hard-depends on identity-kek. The pair is composed together.
            if (next == "identity-kek" && byId.ContainsKey("identity-kek-custody-audit"))
            {
                stack.Push("identity-kek-custody-audit");
            }

            foreach (var dependency in byId[next].Manifest.DependsOn)
            {
                stack.Push(dependency);
            }
        }

        return [.. All.Where(m => seen.Contains(m.Manifest.Id))];
    }

    /// <summary>Every module except <paramref name="id"/> and the modules that hard-depend on it, directly or not.</summary>
    internal static IReadOnlyList<ICdaxModule> WithoutModule(string id)
    {
        var removed = new HashSet<string>(StringComparer.Ordinal) { id };
        bool grew;
        do
        {
            grew = false;
            foreach (var module in All)
            {
                if (!removed.Contains(module.Manifest.Id) && module.Manifest.DependsOn.Any(removed.Contains))
                {
                    removed.Add(module.Manifest.Id);
                    grew = true;
                }
            }
        }
        while (grew);

        return [.. All.Where(m => !removed.Contains(m.Manifest.Id))];
    }

    /// <summary>
    /// Registers <paramref name="modules"/> (each switched on, so optional modules load too), builds the provider, resolves every
    /// multi-registered service and, when <paramref name="start"/> is set, starts and stops every hosted service.
    /// Returns what went wrong, one line per problem. An empty list means the composition degrades correctly.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> RunAsync(IReadOnlyCollection<ICdaxModule> modules, bool start)
    {
        var problems = new List<string>();
        var settings = modules.ToDictionary(m => $"Cdax:Modules:{m.Manifest.Id}:Enabled", _ => (string?)"true", StringComparer.Ordinal);

        // The configuration every install has: a data root, and the documented development opt-out of the data volume (doc 63 section 8).
        var root = Path.Combine(Path.GetTempPath(), "bazaar-modularity-" + Guid.NewGuid().ToString("N"));
        settings["Bazaar:Host:DataRoot"] = root;
        settings["Bazaar:Host:DataVolume:DevOptOut"] = "true";
        // The neutral identity-kek module owns only the file provider. The platform default on Windows is dpapi, which is a separate
        // provider module and not a hard dependency of anything. A composition without it names the file provider every platform has (doc 14).
        if (!modules.Any(m => m.Manifest.Id == "identity-kek-dpapi"))
        {
            settings["Bazaar:Identity:KekProvider"] = "file";
        }

        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IHostEnvironment>(new StubEnvironment());
        services.AddSingleton<IHostApplicationLifetime, StubLifetime>();

        // Provider extras are added before the modules so the modules' own TryAdd registrations defer to them.
        foreach (var extra in _providerExtras.Where(e => modules.Any(m => m.Manifest.Id == e.ModuleId)))
        {
            extra.Register(services, configuration, root);
        }

        try
        {
            services.AddCdaxModules(configuration, modules);
        }
        catch (Exception ex)
        {
            problems.Add("register: " + Describe(ex));
            return problems;
        }

        ServiceProvider provider;
        try
        {
            provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = false, ValidateOnBuild = false });
        }
        catch (Exception ex)
        {
            problems.Add("build: " + Describe(ex));
            return problems;
        }

        await using (provider)
        {
            foreach (var serviceType in services
                .GroupBy(d => d.ServiceType)
                .Where(g => g.Count() > 1 && !g.Key.IsGenericTypeDefinition && !g.Key.ContainsGenericParameters && g.Key != typeof(IHostedService))
                .Select(g => g.Key))
            {
                try
                {
                    _ = provider.GetServices(serviceType).ToArray();
                }
                catch (Exception ex)
                {
                    problems.Add($"resolve all {serviceType.Name}: {Describe(ex)}");
                }
            }

            var hosted = new List<IHostedService>();
            try
            {
                hosted.AddRange(provider.GetServices<IHostedService>());
            }
            catch (Exception ex)
            {
                problems.Add("resolve hosted services: " + Describe(ex));
            }

            if (start)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                foreach (var service in hosted)
                {
                    try
                    {
                        await service.StartAsync(timeout.Token);
                    }
                    catch (Exception ex)
                    {
                        problems.Add($"start {service.GetType().Name}: {Describe(ex)}");
                    }
                }

                foreach (var service in Enumerable.Reverse(hosted))
                {
                    try
                    {
                        await service.StopAsync(timeout.Token);
                    }
                    catch (Exception ex)
                    {
                        problems.Add($"stop {service.GetType().Name}: {Describe(ex)}");
                    }
                }
            }
        }

        return problems;
    }

    private sealed class StubEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;

        public string ApplicationName { get; set; } = "Bazaar.Modularity.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private sealed class StubLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
        }
    }

    /// <summary>The assembly family of the type a "no service" error names, or null when the text names none or the type is unknown.</summary>
    internal static string? MissingTypeFamily(string problem)
    {
        var match = System.Text.RegularExpressions.Regex.Match(problem, @"(?:for type|service for type) '([^']+)'");
        if (!match.Success)
        {
            return null;
        }

        var name = match.Groups[1].Value;
        var open = name.IndexOf('[', StringComparison.Ordinal);
        name = open > 0 ? name[..open] : name;
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, throwOnError: false)).FirstOrDefault(x => x is not null);
        return type is null ? null : Family(type.Assembly.GetName().Name ?? string.Empty);
    }

    /// <summary>The module project family of an assembly name (the suffix of a provider or contract assembly is dropped).</summary>
    internal static string Family(string assembly)
    {
        foreach (var suffix in new[] { ".Abstractions", ".Postgres", ".Contracts" })
        {
            if (assembly.EndsWith(suffix, StringComparison.Ordinal))
            {
                assembly = assembly[..^suffix.Length];
                break;
            }
        }

        return assembly switch
        {
            "Bazaar.GC" => "Bazaar.Server.Gc",
            _ when assembly.StartsWith("Npgsql", StringComparison.Ordinal) => "Npgsql",
            _ => assembly,
        };
    }

    /// <summary>
    /// Problems that count for <paramref name="modules"/> alone: a missing service owned by one of these modules' own families
    /// (its storage provider, which is its own module) is tolerated, because that is the module's own store being absent, not a
    /// dependency on another module.
    /// </summary>
    internal static IReadOnlyList<string> Foreign(IReadOnlyCollection<ICdaxModule> modules, IEnumerable<string> problems)
    {
        // Npgsql: no database is installed in a unit run, so a store that needs one is the module's own storage being absent.
        var own = modules.Select(m => Family(m.GetType().Assembly.GetName().Name ?? string.Empty)).Append("Npgsql").ToHashSet(StringComparer.Ordinal);
        return [.. problems.Where(p => MissingTypeFamily(p) is not { } family || !own.Contains(family))];
    }

    private static string Describe(Exception ex)
    {
        var inner = ex;
        while (inner.InnerException is not null)
        {
            inner = inner.InnerException;
        }

        var text = inner.GetType().Name + ": " + inner.Message.ReplaceLineEndings(" ");
        return text.Length > 300 ? text[..300] : text;
    }
}
