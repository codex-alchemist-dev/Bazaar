using System.Collections.Concurrent;
using Bazaar.Degradation;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Providers.ClaudeCode;

/// <summary>The steps of Claude Code guided setup (docs/design/91 section 14, step 7), in order.</summary>
public enum ClaudeCodeSetupStep
{
    Terms,
    Binary,
    LoginFolder,
    LoginOwner,
    Settings,
}

public enum ClaudeCodeStepStatus
{
    Ok,
    Failed,
    Skipped,
}

public sealed record ClaudeCodeStepResult(ClaudeCodeSetupStep Step, ClaudeCodeStepStatus Status, string Message);

/// <summary>What the operator filled in. Nothing here is a credential.</summary>
public sealed record ClaudeCodeSetupRequest
{
    /// <summary>True when the operator accepted the terms summary shown by <see cref="ClaudeCodeTermsSummary.Points"/>.</summary>
    public bool AcceptedTerms { get; init; }

    /// <summary>Path of the <c>claude</c> program. Empty means look it up on PATH.</summary>
    public string BinaryPath { get; init; } = "";

    /// <summary>The Claude configuration folder the operator signed in to (login mode).</summary>
    public string ConfigDir { get; init; } = "";

    /// <summary>The one human whose login this is, as <c>user:&lt;id&gt;</c>.</summary>
    public string LoginOwner { get; init; } = "";

    public IReadOnlyList<string> Models { get; init; } = [];
}

/// <summary>The report: the steps, and the settings to apply once every step is Ok (null until then).</summary>
public sealed record ClaudeCodeSetupReport(IReadOnlyList<ClaudeCodeStepResult> Steps, ClaudeCodeOptions? Settings)
{
    public bool Ready => Settings is not null;
}

/// <summary>The terms summary the operator accepts (docs/design/91 section 2, rules T6 and T10). Fixed text, shown as is.</summary>
public static class ClaudeCodeTermsSummary
{
    public static IReadOnlyList<string> Points { get; } =
    [
        "Bazaar runs the unmodified claude program. You sign in to it yourself, in your own terminal; Bazaar never sees or stores the login.",
        "One login serves one person. Do not share it with other people.",
        "Running agents all day is not ordinary, individual use. Anthropic may limit or suspend the account without notice.",
        "Hosting the program in a product requires agreeing to Anthropic's Commercial Terms.",
    ];
}

/// <summary>Keeps the operator's terms acceptance with its time (rule T6).</summary>
public interface IClaudeCodeAcknowledgementStore
{
    ValueTask<DateTimeOffset?> GetAcknowledgedAtAsync(CancellationToken cancellationToken);

    /// <summary>Records the first acceptance. A later call does not move the time.</summary>
    ValueTask RecordAsync(DateTimeOffset acknowledgedAt, CancellationToken cancellationToken);
}

/// <summary>Names the Claude Code part that has no durable store and reports it to health. Resolution-time, never throws.</summary>
public static class ClaudeCodeDegradation
{
    /// <summary>The module id used on health entries.</summary>
    public const string Module = "claude-code-cli";

    /// <summary>What the durable acknowledgement store needs: a database-backed settings store.</summary>
    public const string DurableStoreNeed = "a database-backed settings store (ISettingStore)";

    /// <summary>Builds the degraded part for <paramref name="part"/> and reports it when a health sink is registered.</summary>
    public static DegradedPart Report(IServiceProvider sp, string part)
    {
        ArgumentNullException.ThrowIfNull(sp);
        DegradedPart degraded = new(Module, part, [DurableStoreNeed]);
        sp.GetService<IDegradedParts>()?.Report(degraded.Module, degraded.Part, degraded.Missing);
        return degraded;
    }
}

/// <summary>
/// <see cref="IClaudeCodeAcknowledgementStore"/> for a host with no durable settings store (owner, 2026-12-06: no in-memory
/// fallback; doc 91 T6 and T10: the acceptance is stored with its timestamp). Nothing is held: the terms read as not accepted, and
/// recording one throws <see cref="PartUnavailableException"/>, so the provider cannot be turned on.
/// </summary>
public sealed class UnavailableClaudeCodeAcknowledgementStore(DegradedPart part) : IClaudeCodeAcknowledgementStore
{
    /// <summary>The degraded part, for health.</summary>
    public DegradedPart Part { get; } = part ?? throw new ArgumentNullException(nameof(part));

    /// <inheritdoc />
    public ValueTask<DateTimeOffset?> GetAcknowledgedAtAsync(CancellationToken cancellationToken) => ValueTask.FromResult<DateTimeOffset?>(null);

    /// <inheritdoc />
    public ValueTask RecordAsync(DateTimeOffset acknowledgedAt, CancellationToken cancellationToken) =>
        ValueTask.FromException(new PartUnavailableException(Part));
}

/// <summary>In-memory store for tests. No host composition registers it (owner, 2026-12-06); the durable one rides the admin settings (doc 51).</summary>
public sealed class InMemoryClaudeCodeAcknowledgementStore : IClaudeCodeAcknowledgementStore
{
    private readonly ConcurrentQueue<DateTimeOffset> _at = new();

    public ValueTask<DateTimeOffset?> GetAcknowledgedAtAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<DateTimeOffset?>(_at.TryPeek(out var v) ? v : null);

    public ValueTask RecordAsync(DateTimeOffset acknowledgedAt, CancellationToken cancellationToken)
    {
        if (_at.IsEmpty)
        {
            _at.Enqueue(acknowledgedAt);
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Claude Code guided setup, run as data for the admin panel. It checks only that things exist (the program, the login folder)
/// and never opens a file inside the login folder (rule T2). It stops at the first failing step; later steps are Skipped.
/// </summary>
public sealed class ClaudeCodeGuidedSetup(IClaudeCodeAcknowledgementStore acknowledgements, TimeProvider? time = null, string? pathVariable = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly string _path = pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? "";

    /// <summary>The command the operator runs in their own terminal to sign in (rule T4).</summary>
    public static string SignInCommand(string configDir) =>
        OperatingSystem.IsWindows()
            ? $"set CLAUDE_CONFIG_DIR={configDir} && claude"
            : $"CLAUDE_CONFIG_DIR={configDir} claude";

    public async Task<ClaudeCodeSetupReport> RunAsync(ClaudeCodeSetupRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var steps = new List<ClaudeCodeStepResult>();

        DateTimeOffset? acknowledgedAt;
        try
        {
            if (request.AcceptedTerms)
            {
                await acknowledgements.RecordAsync(_time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            }

            acknowledgedAt = await acknowledgements.GetAcknowledgedAtAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PartUnavailableException unavailable)
        {
            // No durable store (owner, 2026-12-06): the acceptance cannot be kept, so setup stops here and says why.
            Add(steps, Fail(ClaudeCodeSetupStep.Terms, "The acceptance cannot be stored: " + unavailable.Part.Reason + "."));
            return Stop(steps);
        }

        if (!Add(steps, acknowledgedAt is null
                ? Fail(ClaudeCodeSetupStep.Terms, "The terms summary has not been accepted. Setup stops until it is.")
                : Ok(ClaudeCodeSetupStep.Terms, "The terms summary is accepted.")))
        {
            return Stop(steps);
        }

        var binary = ResolveBinary(request.BinaryPath);
        if (!Add(steps, binary is null
                ? Fail(ClaudeCodeSetupStep.Binary, "The claude program was not found. Install it, or give its full path.")
                : Ok(ClaudeCodeSetupStep.Binary, "The claude program was found.")))
        {
            return Stop(steps);
        }

        if (!Add(steps, string.IsNullOrWhiteSpace(request.ConfigDir) || !Directory.Exists(request.ConfigDir)
                ? Fail(ClaudeCodeSetupStep.LoginFolder, "The login folder does not exist. Sign in with: " + SignInCommand(string.IsNullOrWhiteSpace(request.ConfigDir) ? "<folder>" : request.ConfigDir))
                : Ok(ClaudeCodeSetupStep.LoginFolder, "The login folder exists. Its contents are not read.")))
        {
            return Stop(steps);
        }

        var owner = request.LoginOwner.Trim();
        if (!Add(steps, !owner.StartsWith("user:", StringComparison.Ordinal) || owner.Length <= 5
                ? Fail(ClaudeCodeSetupStep.LoginOwner, "Name the one person this login belongs to, for example user:owner.")
                : Ok(ClaudeCodeSetupStep.LoginOwner, "The login belongs to " + owner + ".")))
        {
            return Stop(steps);
        }

        steps.Add(Ok(ClaudeCodeSetupStep.Settings, "Ready to apply."));
        var settings = new ClaudeCodeOptions
        {
            Enabled = true,
            AuthMode = ClaudeCodeAuthMode.Login,
            BinaryPath = binary!,
            ConfigDir = request.ConfigDir,
            LoginOwner = owner,
            TermsAcknowledgedAt = acknowledgedAt,
            Models = [.. request.Models],
        };
        return new ClaudeCodeSetupReport(steps, settings);
    }

    private string? ResolveBinary(string explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return File.Exists(explicitPath) ? Path.GetFullPath(explicitPath) : null;
        }

        var names = OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : ["claude"];
        foreach (var dir in _path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static bool Add(List<ClaudeCodeStepResult> steps, ClaudeCodeStepResult step)
    {
        steps.Add(step);
        return step.Status == ClaudeCodeStepStatus.Ok;
    }

    private static ClaudeCodeSetupReport Stop(List<ClaudeCodeStepResult> steps)
    {
        foreach (var step in Enum.GetValues<ClaudeCodeSetupStep>().Where(s => steps.All(r => r.Step != s)))
        {
            steps.Add(new ClaudeCodeStepResult(step, ClaudeCodeStepStatus.Skipped, "Not run: an earlier step failed."));
        }

        return new ClaudeCodeSetupReport(steps, null);
    }

    private static ClaudeCodeStepResult Ok(ClaudeCodeSetupStep step, string message) => new(step, ClaudeCodeStepStatus.Ok, message);

    private static ClaudeCodeStepResult Fail(ClaudeCodeSetupStep step, string message) => new(step, ClaudeCodeStepStatus.Failed, message);
}
