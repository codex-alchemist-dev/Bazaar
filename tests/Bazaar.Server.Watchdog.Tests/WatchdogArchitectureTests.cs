using System.Reflection;

namespace Bazaar.Server.Watchdog.Tests;

/// <summary>
/// The detector never acts (doc 75 sections 5.2, 8 and 9). The code that decides "restart this" must never be code that may itself be
/// hung, so this module has no process API, no service-host provider and no method that restarts, kills or starts anything.
/// </summary>
public sealed class WatchdogArchitectureTests
{
    private static readonly Assembly[] _assemblies = [typeof(WatchdogComponent).Assembly, typeof(IWatchdogClient).Assembly];

    private static readonly string[] _forbiddenReferences =
        ["System.Diagnostics.Process", "System.ServiceProcess", "Microsoft.Extensions.Hosting.WindowsServices", "Microsoft.Extensions.Hosting.Systemd"];

    private static readonly string[] _sourceDirs = ["src/Bazaar.Server.Watchdog", "src/Bazaar.Server.Watchdog.Abstractions"];

    private static readonly string[] _actingNames = ["Restart", "RestartAsync", "Kill", "KillAsync", "Start", "StartProcess", "Terminate", "Stop"];

    [Fact]
    public void No_module_assembly_references_a_process_api_or_a_service_host()
    {
        foreach (var assembly in _assemblies)
        {
            var referenced = assembly.GetReferencedAssemblies().Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var forbidden in _forbiddenReferences)
            {
                Assert.DoesNotContain(forbidden, referenced);
            }
        }
    }

    [Fact]
    public void No_type_declares_a_method_that_restarts_kills_or_starts_anything()
    {
        var offenders = _assemblies
            .SelectMany(a => a.GetTypes())
            .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Select(m => (Type: t, Method: m)))
            .Where(x => _actingNames.Contains(x.Method.Name, StringComparer.Ordinal))
            .Select(x => $"{x.Type.FullName}.{x.Method.Name}")
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_source_never_mentions_the_process_api()
    {
        var root = FindRoot();
        var files = _sourceDirs
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("\\obj\\", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(files);

        var hits = files
            .Where(f =>
            {
                var text = File.ReadAllText(f);
                return text.Contains("System.Diagnostics.Process", StringComparison.Ordinal)
                    || text.Contains("Process.Start", StringComparison.Ordinal)
                    || text.Contains("ProcessStartInfo", StringComparison.Ordinal);
            })
            .ToList();

        Assert.Empty(hits);
    }

    internal static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Bazaar.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Bazaar.slnx not found above the test output.");
    }
}

/// <summary>Resibo's recorded gap, "no Core API calls Kick", cannot recur (doc 75 sections 6 and 9).</summary>
public sealed class LoopRegistrationTests
{
    [Fact]
    public void Every_hosted_loop_in_the_watchdog_module_names_a_service_the_component_registers()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new WatchdogComponent().AddServices(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var registered = ((IWatchdogReader)provider.GetService(typeof(IWatchdogReader))!).Check().States
            .Select(s => s.ServiceId).ToHashSet(StringComparer.Ordinal);

        var problems = LoopRegistrationAudit.Violations(typeof(WatchdogComponent).Assembly.GetTypes(), registered);

        Assert.Empty(problems);
        Assert.Contains(WatchdogDetectorLoop.ServiceId, registered);
    }

    private sealed class UnwatchedLoop : Microsoft.Extensions.Hosting.BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }

    [WatchedLoop("ghost")]
    private sealed class GhostLoop : Microsoft.Extensions.Hosting.BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }

    [Fact]
    public void A_loop_with_no_attribute_or_an_unregistered_service_is_a_violation_and_an_exemption_needs_a_reason()
    {
        var registered = new HashSet<string>(["real"], StringComparer.Ordinal);

        var problems = LoopRegistrationAudit.Violations([typeof(UnwatchedLoop), typeof(GhostLoop)], registered);
        Assert.Equal(2, problems.Count);

        var exempt = new Dictionary<Type, string> { [typeof(UnwatchedLoop)] = "one-shot at start", [typeof(GhostLoop)] = string.Empty };
        Assert.Single(LoopRegistrationAudit.Violations([typeof(UnwatchedLoop), typeof(GhostLoop)], registered, exempt));
    }
}
