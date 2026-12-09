using Bazaar.Server.Agents.Turns.Subagents;
using Bazaar.Server.CodingEdit;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingGit.GitHub;
using Bazaar.Server.CodingPermissions;
using Bazaar.Server.CodingPermissions.Git;
using Bazaar.Server.CodingPermissions.Postgres;
using Bazaar.Server.CodingReview;
using Bazaar.Server.CodingRunner;
using Bazaar.Server.CodingStore.Postgres;
using Bazaar.Server.CodingWorkspace.GitHub;
using Bazaar.Server.GitHub.Adapter;
using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.RepoMap;
using Bazaar.Server.RepoMap.Roslyn;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Subagents;
using Bazaar.Server.WebAdmin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Host.Composition;

/// <summary>Host settings for the coding harness adapters.</summary>
public sealed class CodingHarnessHostOptions
{
    /// <summary>
    /// The root the host <see cref="GitWorkspace"/> was configured with (<see cref="GitWorkspaceOptions.RootPath"/>).
    /// Required before the git adapters resolve.
    /// </summary>
    public string? WorkspaceRoot { get; set; }
}

/// <summary>
/// Composes the coding harness (doc 17, "Module layout") in the host. The feature code lives in the coding modules and their
/// provider projects; this class only calls their registration extensions, in the order the harness has always bound them. The
/// harness is off unless <c>Coding:Harness:Enabled</c> is true; when off it registers nothing. When on, every adapter dependency
/// that has no default must come from the host. Ports with no production source yet are checked at host start
/// (<see cref="CodingHarnessPorts"/>), so a missing one degrades the harness (the host starts, the harness stays disabled, and a health entry names the port). Adapters are registered with TryAdd
/// and lazily, so a host registration made first always wins, and a dependency that is still unbound fails only when that service
/// is first resolved, never opening a gate.
/// </summary>
public static class CodingHarnessHostExtensions
{
    /// <summary>Registers the coding modules and the host adapters, when <c>Coding:Harness:Enabled</c> is true.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Host configuration; the harness reads <c>Coding:Harness:Enabled</c> from it. Null means off.</param>
    /// <param name="configure">Host settings, applied only when the harness is on.</param>
    public static IServiceCollection AddBazaarCodingHarness(
        this IServiceCollection services,
        IConfiguration? configuration = null,
        Action<CodingHarnessHostOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!IsEnabled(configuration))
        {
            return services;
        }

        var options = new CodingHarnessHostOptions();
        configure?.Invoke(options);
        // Operator setting (doc 17, PROPOSED): the host git workspace root, when the host composition did not give one. The agent's own work share
        // (IWorkShareLayout) still decides where an agent's worktrees go; this root is the fallback and the shared clone area.
        options.WorkspaceRoot ??= configuration?["Coding:Harness:WorkspaceRoot"]
            ?? (configuration?["Bazaar:Host:DataRoot"] is { Length: > 0 } dataRoot ? Path.Combine(dataRoot, "coding-workspace") : null);
        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);

        services.AddRunningTurnParentDirectory();
        services.AddBazaarCodingHarnessAgentPorts(configuration!);
        // The GitHub workspace binds the git ports: the repository directory and sources, the workspace, the git engine and the push port.
        services.AddBazaarCodingGitHub(configuration!, WorkspaceRootOf);
        // The forge provider for owner and name rules, composed by the host (plain Add, so it wins over the neutral default).
        services.AddBazaarCodingWorkspaceGitHub();
        services.AddBazaarCodingTaskWorkspace(configuration);
        services.AddBazaarCodingPermissions();
        services.AddBazaarCodingEdit();
        services.AddBazaarRepoMap();
        // No production binding exists for these two ports yet (the repo workspace has no worktree key; the review sources need the PR, board and GC readers).
        // The stand-ins make the harness assemble, and the tools that read them answer "unavailable"; a module that binds them first wins (TryAdd).
        services.TryAddSingleton<Bazaar.Server.RepoMap.IRepoWorkspace>(new UnavailableRepoWorkspace(new Bazaar.Degradation.DegradedPart("coding-runner", "repo-workspace", ["a worktree-aware IRepoWorkspace"])));
        services.TryAddSingleton<Bazaar.Server.CodingReview.IReviewModelDirectory, UnavailableReviewModelDirectory>();
        services.TryAddSingleton<Bazaar.Server.CodingReview.IReviewerSession>(new UnavailableReviewerSession(new Bazaar.Degradation.DegradedPart("coding-review", "reviewer-session", ["a read-only reviewer run"])));
        services.TryAddSingleton<Bazaar.Server.CodingReview.IReviewResultSink>(new UnavailableReviewResultSink(new Bazaar.Degradation.DegradedPart("coding-review", "review-sink", ["a destination for review reports"])));
        services.TryAddSingleton<Bazaar.Server.CodingReview.IReviewContextSources>(new UnavailableReviewContextSources(new Bazaar.Degradation.DegradedPart("coding-review", "review-sources", ["pull request, task card, chat and check readers"])));
        services.AddBazaarRepoMapRoslyn();
        services.AddBazaarCodingGit();
        services.AddBazaarCodingReview();
        services.AddBazaarSubagents();
        services.AddBazaarCodingToolDispatch();
        services.AddBazaarCodingRuntimeSubagentPort();

        // Durable traces over tool_calls when a Postgres data source is bound, in-process otherwise (see the Postgres provider).
        services.AddBazaarCodingStorePostgres();

        // Push approvals: the approval-backed candidates, the push gate with approval filing, and the generic policy adapter.
        services.AddBazaarCodingPermissionsPostgres();
        services.AddBazaarCodingPushGate();
        services.AddBazaarCodingToolPolicy();

        // Server-owned concretes. Each is a no-op when its owner already registered the service (TryAdd); otherwise it resolves
        // through its own constructor, so an unbound dependency of it fails at first resolution.
        services.TryAddSingleton<KillSwitchEngine>();
        services.TryAddSingleton<SubagentRunner>();
        services.TryAddSingleton<IToolPolicyEngine, ToolPolicyEngine>();

        // GitHub side (doc 21). The token provider and the adapter are the concretes in Bazaar.Server.GitHub; their own dependencies
        // (the identity token client, the HTTP client) are the host's to bind.
        services.TryAddSingleton(sp => Bazaar.Server.GitHub.GitHubRegistration.CreateTokenProvider(sp));
        // The fetch and push credential seam (doc 52): a short-lived token narrowed to the one repository being fetched or pushed.
        services.AddBazaarGitHubCredentialSource();
        // No database: the Unavailable stand-in (no rate window kept). AddBazaarGitHubPostgres replaces it; the GitHub module may be off.
        services.TryAddSingleton<IGitHubRateState>(sp => new Bazaar.Server.GitHub.UnavailableGitHubRateState(Bazaar.Server.GitHub.GitHubDegradation.Report(sp, "rate-state")));
        // The adapter's options come from the same section the GitHub module reads (Bazaar:GitHub:Adapter), so the API base address
        // (GitHub Enterprise Server, or a test double) is one setting. The adapter refuses a base address that is not https.
        services.TryAddSingleton(GitHubAdapterOptions.FromConfiguration(configuration));
        services.TryAddSingleton<IGitHubAdapter, GitHubAdapter>();

        // Degrade at host start if a port with no production source is unbound: the host starts, the harness stays disabled, and a
        // health entry names the ports (owner, 2026-12-06).
        services.TryAddSingleton<CodingHarnessAvailability>();
        services.AddSingleton<IAdminHealthSource, CodingHarnessHealthSource>();
        services.AddSingleton<IHostedService>(sp => new CodingHarnessStartupCheck(
            services,
            sp.GetRequiredService<CodingHarnessAvailability>(),
            sp.GetService<ILogger<CodingHarnessStartupCheck>>()));

        return services;
    }

    private static bool IsEnabled(IConfiguration? configuration) =>
        bool.TryParse(configuration?["Coding:Harness:Enabled"], out var enabled) && enabled;

    private static string WorkspaceRootOf(IServiceProvider sp) =>
        sp.GetRequiredService<CodingHarnessHostOptions>().WorkspaceRoot
            ?? throw new InvalidOperationException("CodingHarnessHostOptions.WorkspaceRoot must match the host GitWorkspace root.");
}
