using Bazaar.Contracts.Telemetry;
using Bazaar.Diagnostics.Ingestion;
using Bazaar.Erasure.Abstractions;
using Bazaar.Resilience;
using Bazaar.Server.Security.Audit;
using Cdax.Telemetry.Redaction;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Diagnostics.Adapters;

/// <summary>Builds the intake service for one authenticated connection, which is what decides install ownership.</summary>
public sealed class CrashIntakeFactory(ICrashIntakeStore store, ICrashPayloadSealer sealer, IAuditLog audit, ISymbolicator symbolicator, TimeProvider clock, CrashFilingOptions options)
{
    /// <summary>Creates the service for a connection whose devices own the installs <paramref name="ownership"/> accepts.</summary>
    public CrashIntakeService Create(IInstallOwnershipResolver ownership) =>
        new(new CrashIngestionPipeline(ownership, new Redactor(), symbolicator), store, sealer, audit, clock, options);
}

/// <summary>The filer used until the owner registers the system GitHub App: every call fails, so the outbox keeps its rows and backs off.</summary>
public sealed class UnavailableCrashIssueFiler : ICrashIssueFiler
{
    /// <inheritdoc />
    public Task<int> CreateIssueAsync(Cdax.Telemetry.Grouping.IssueText issue, CancellationToken ct = default) => throw Unavailable();

    /// <inheritdoc />
    public Task CommentAsync(int issueNumber, string text, CancellationToken ct = default) => throw Unavailable();

    /// <inheritdoc />
    public Task ReopenAsync(int issueNumber, string text, CancellationToken ct = default) => throw Unavailable();

    private static InvalidOperationException Unavailable() => new("The system GitHub App is not configured.");
}

/// <summary>The budget used until the quota service (doc 05, doc 15) is bound: nothing is reserved, so diagnosis stays paused.</summary>
public sealed class UnavailableDiagnosisBudget : ICrashDiagnosisBudget
{
    /// <inheritdoc />
    public Task<bool> TryReserveAsync(long estimatedTokens, CancellationToken ct = default) => Task.FromResult(false);

    /// <inheritdoc />
    public Task SettleAsync(long reservedTokens, long usedTokens, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>The symbol lookup used until the release symbol bundles of doc 37 exist: every report is kept with symbols marked missing.</summary>
public sealed class NoSymbolsSymbolicator : ISymbolicator
{
    /// <inheritdoc />
    public SymbolsState Resolve(Bazaar.Contracts.Telemetry.CrashReport report) => SymbolsState.Missing;
}

/// <summary>Composition of the crash diagnostics module. The host calls it once.</summary>
public static class DiagnosticsModule
{
    /// <summary>The resilience client name of the crash issue filer (doc 05 "Outbound resilience").</summary>
    public const string CrashFilerClientName = "crash-filer";

    /// <summary>The configuration key of the GitHub REST API root the crash filer files issues against (for example GitHub Enterprise Server's <c>/api/v3</c>).</summary>
    public const string GitHubApiBaseAddressKey = "Bazaar:GitHub:ApiBaseAddress";

    /// <summary>The API root used when <see cref="GitHubApiBaseAddressKey"/> is not set: github.com.</summary>
    public static readonly Uri DefaultGitHubApiBaseAddress = new("https://api.github.com/");

    /// <summary>
    /// Reads the GitHub API root from configuration. Unset or empty uses <see cref="DefaultGitHubApiBaseAddress"/>. A value that is not an
    /// absolute http or https address fails at startup, so a typo never sends crash reports to an unintended host.
    /// </summary>
    public static Uri GitHubApiBaseAddress(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration[GitHubApiBaseAddressKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            return DefaultGitHubApiBaseAddress;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            throw new InvalidOperationException($"{GitHubApiBaseAddressKey} must be an absolute http or https address.");
        }

        return uri;
    }

    private static HttpClient CreateGitHubClient(IServiceProvider sp, Uri baseAddress)
    {
        var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient(CrashFilerClientName);
        client.BaseAddress = baseAddress;
        return client;
    }

    /// <summary>The configuration section the crash options are read from, until doc 03's settings registry hook exists.</summary>
    public const string ConfigurationSection = "Diagnostics:Crash";

    /// <summary>Registry key <c>telemetry.crash.diagnosis</c> (doc 43 section 7) and the config key that stands in for it.</summary>
    public const string DiagnosisSettingKey = "telemetry.crash.diagnosis";

    /// <summary>
    /// Registers the sealer, intake factory, dispatcher, diagnosis service, erasure participant and maintenance service. Expects
    /// <see cref="ICrashKeyStore"/> and <see cref="IAuditLog"/> to be registered, and the stores from <c>AddBazaarDiagnosticsPostgres</c>
    /// (Bazaar.Server.Diagnostics.Postgres) to be added by the host. The GitHub filer is a seam: until the host registers it, filing stays
    /// off.
    /// </summary>
    public static IServiceCollection AddBazaarDiagnosticsModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var githubApi = GitHubApiBaseAddress(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        var options = new CrashFilingOptions
        {
            IssueRepo = section["IssueRepo"] ?? string.Empty,
            IssuesPerDay = section.GetValue("IssuesPerDay", 20),
        };
        services.TryAddSingleton(options);
        services.TryAddSingleton(CrashRetentionPolicy.Default);
        services.TryAddSingleton(CrashSealingOptions.Default);
        services.TryAddSingleton<ISymbolicator, NoSymbolsSymbolicator>();
        services.TryAddSingleton(TimeProvider.System);

        services.TryAddSingleton<ICrashPayloadSealer, PersonKeyCrashSealer>();
        services.TryAddSingleton<CrashIntakeFactory>();
        services.AddBazaarHttpClient(CrashFilerClientName, HttpResilienceProfile.Api());
        services.TryAddSingleton<ICrashIssueFiler>(sp =>
            sp.GetService<IExternalCrashIssueFiler>() is { Active: true } external
                ? external
                : sp.GetService<ICrashGitHubTokenSource>() is { } tokens
                ? new GitHubCrashIssueFiler(
                    CreateGitHubClient(sp, githubApi), tokens, sp.GetRequiredService<CrashFilingOptions>())
                : new UnavailableCrashIssueFiler());
        services.TryAddSingleton<CrashActionDispatcher>();
        services.TryAddSingleton(new CrashDiagnosisOptions(
            Enum.TryParse<CrashDiagnosisMode>(section["Diagnosis"], ignoreCase: true, out var mode) ? mode : CrashDiagnosisMode.Ask,
            section.GetValue("PostDiagnosisToIssue", false)));
        services.TryAddSingleton<ICrashDiagnosisBudget, UnavailableDiagnosisBudget>();
        services.TryAddSingleton(sp => new CrashDiagnosisService(
            sp.GetRequiredService<ICrashIntakeStore>(),
            sp.GetRequiredService<ICrashReportReader>(),
            sp.GetRequiredService<ICrashPayloadSealer>(),
            sp.GetService<ICrashDiagnosisModel>(),
            sp.GetRequiredService<ICrashDiagnosisBudget>(),
            sp.GetRequiredService<ICrashDiagnosisStore>(),
            sp.GetRequiredService<ICrashIssueFiler>(),
            sp.GetRequiredService<IAuditLog>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<CrashDiagnosisOptions>()));
        services.AddSingleton<IErasureParticipant, CrashErasureParticipant>();
        services.TryAddSingleton(new AttachmentUploadOptions
        {
            SessionLifetime = TimeSpan.FromMinutes(section.GetValue("AttachmentSessionMinutes", 10)),
        });
        services.TryAddSingleton(new PendingAttachmentOptions
        {
            Lifetime = TimeSpan.FromMinutes(section.GetValue("PendingAttachmentMinutes", 10)),
        });
        services.TryAddSingleton<AttachmentUploadAssembler>();
        services.TryAddSingleton<ICrashConnectionRelease, CrashConnectionRelease>();
        services.TryAddSingleton<IPendingAttachmentStore, InMemoryPendingAttachmentStore>();
        services.AddSingleton<Bazaar.Server.Wire.Connection.IWireRequestHandler, CrashSubmitHandler>();
        services.AddSingleton<Bazaar.Server.Wire.Connection.IWireRequestHandler, CrashAttachmentBeginHandler>();
        services.AddSingleton<Bazaar.Server.Wire.Connection.IWireRequestHandler, CrashAttachmentChunkHandler>();
        services.AddSingleton<Bazaar.Server.Wire.Connection.IWireRequestHandler, CrashAttachmentEndHandler>();
        services.AddHostedService<CrashMaintenanceService>();
        return services;
    }
}
