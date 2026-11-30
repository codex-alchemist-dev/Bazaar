using System.Globalization;
using Cdax.Kodo.Modules;

namespace Bazaar.Server.Providers.ClaudeCode;

/// <summary>
/// The Claude Code provider's module health contract (docs/design/91 section 9, doc 46 section 10). Facts only, and no paid call:
/// the self-test runs <c>claude --version</c>. Liveness does no I/O. Readiness reads the lane state, so it cannot hang.
/// </summary>
public sealed class ClaudeCodeHealth(
    ClaudeCodeOptions options,
    IClaudeCodeLaneState lane,
    IClaudeCodeProcessRunner runner,
    TimeProvider? time = null) : IModuleHealth
{
    /// <summary>The module id Kodo reports under.</summary>
    public const string Id = "claude-code-cli";

    private const int _versionTextMax = 80;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string ModuleId => Id;

    public IReadOnlyList<DependencyDeclaration> Dependencies { get; } = [];

    public ValueTask<HealthResult> LivenessAsync(CancellationToken ct) => ValueTask.FromResult(HealthResult.Pass());

    public ValueTask<HealthResult> ReadinessAsync(CancellationToken ct)
    {
        var status = lane.Current;
        var facts = string.Create(
            CultureInfo.InvariantCulture,
            $"last success {(status.LastSuccessAt is { } ok ? ok.ToString("O", CultureInfo.InvariantCulture) : "never")}, last error {status.LastErrorClass ?? "none"}, ignored events {status.IgnoredEvents}");
        if (!status.Up)
        {
            return ValueTask.FromResult(new HealthResult(HealthStatus.Fail, $"down: {status.DownReason}; {facts}"));
        }

        if (status.RateLimitedUntil is { } until)
        {
            return ValueTask.FromResult(new HealthResult(HealthStatus.Warn, $"rate limited until {until.ToString("O", CultureInfo.InvariantCulture)}; {facts}"));
        }

        return ValueTask.FromResult(new HealthResult(HealthStatus.Pass, $"ready; {facts}"));
    }

    public async ValueTask<SelfTestResult> SelfTestAsync(SelfTestScope scope, CancellationToken ct)
    {
        var started = _time.GetTimestamp();
        var executable = ClaudeCodeBinary.Resolve(options.BinaryPath);
        if (executable is null)
        {
            return Self(HealthStatus.Fail, "the claude program was not found", started);
        }

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in ClaudeCodeAdapter.BaseEnvironmentNames)
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                env[name] = value;
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var invocation = new ClaudeCodeInvocation(executable, ["--version"], "", Path.GetTempPath(), env);
            await using var run = await runner.StartAsync(invocation, timeout.Token).ConfigureAwait(false);
            string? first = null;
            await foreach (var line in run.ReadLinesAsync(timeout.Token).ConfigureAwait(false))
            {
                first ??= line;
            }

            var version = Clean(first);
            return version.Length == 0
                ? Self(HealthStatus.Fail, "claude --version printed nothing", started)
                : Self(HealthStatus.Pass, "claude --version: " + version, started);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Self(HealthStatus.Fail, "claude --version did not answer in time", started);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return Self(HealthStatus.Fail, "claude --version could not be run", started);
        }
    }

    /// <summary>Keeps only a short, printable first line, so odd output cannot flood or confuse the report.</summary>
    private static string Clean(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return "";
        }

        var text = new string([.. line.Trim().Where(c => !char.IsControl(c))]);
        return text.Length > _versionTextMax ? text[.._versionTextMax] : text;
    }

    private SelfTestResult Self(HealthStatus status, string reason, long started) => new(status, _time.GetElapsedTime(started), true, reason);
}
