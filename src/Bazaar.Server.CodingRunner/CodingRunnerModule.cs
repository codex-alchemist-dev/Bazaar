using Bazaar.Degradation;
using Bazaar.Server.CodingGit;
using Bazaar.Server.CodingPermissions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.CodingRunner;

/// <summary>Registration for the coding tool runner.</summary>
public static class CodingRunnerModule
{
    /// <summary>
    /// Registers <see cref="CodingToolRunner"/>. The recorder, the worktree locks and the handlers come from the host; the
    /// permission gate and the worktree locks are not defaulted: without them the runner refuses every call instead of running tools unguarded.
    /// </summary>
    public static IServiceCollection AddBazaarCodingRunner(this IServiceCollection services, CodingToolRunnerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var resolved = options ?? new CodingToolRunnerOptions();
        resolved.Validate();
        services.TryAddSingleton(resolved);
        services.TryAddSingleton(TimeProvider.System);
        // The permission gate (IToolCallRecorder, coding-permissions) and the worktree locks (coding-git) are owned by other modules.
        // Without either, the runner refuses every call (fail closed): no tool runs unchecked, and the host still starts.
        services.TryAddSingletonOrUnavailable<ICodingToolRunner>(
            "coding-runner",
            "runner",
            [typeof(IToolCallRecorder), typeof(IWorktreeLocks)],
            sp => new CodingToolRunner(
                sp.GetServices<ICodingToolHandler>(),
                sp.GetRequiredService<IToolCallRecorder>(),
                sp.GetRequiredService<IWorktreeLocks>(),
                sp.GetRequiredService<CodingToolRunnerOptions>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetService<ToolResults.IToolResultSpiller>(),
                sp.GetService<Microsoft.Extensions.Logging.ILogger<CodingToolRunner>>()),
            part => new UnavailableCodingToolRunner(part));
        return services;
    }
}

/// <summary>
/// The tool runner when the permission gate or the worktree locks are not installed. It runs no tool and records nothing: every call
/// is refused with the code <c>unavailable</c>, so nothing executes unchecked.
/// </summary>
/// <param name="part">What is missing.</param>
internal sealed class UnavailableCodingToolRunner(DegradedPart part) : ICodingToolRunner
{
    /// <inheritdoc />
    public ValueTask<CodingToolResult> RunAsync(CodingToolCall toolCall, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(toolCall);
        var message = "The tool runner is " + part.Reason + ", so the call did not run.";
        return ValueTask.FromResult(new CodingToolResult(
            CodingToolStatus.Denied,
            ExitCode: null,
            Output: "{\"error\":\"unavailable\",\"part\":\"" + part.Name + "\"}",
            ErrorCode: "unavailable",
            Message: message));
    }
}
