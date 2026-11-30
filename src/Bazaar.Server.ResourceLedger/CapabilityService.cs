using System.Collections.Concurrent;
using Bazaar.Server.HardwareProbe;
using Bazaar.Server.Security.Audit;

namespace Bazaar.Server.ResourceLedger;

/// <summary>Where running components report the path they take. A check reads it; nothing here decides whether the path is right.</summary>
public sealed class ActualPathRegistry : IActualPathReporter
{
    private readonly ConcurrentDictionary<(string CheckId, string Subject), string> _paths = new();

    /// <inheritdoc />
    public void Report(string checkId, string subject, string actualPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkId);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(actualPath);
        _paths[(checkId, subject)] = actualPath;
    }

    /// <summary>The reported path, or null when nothing reported one.</summary>
    public string? Get(string checkId, string subject) => _paths.TryGetValue((checkId, subject), out var p) ? p : null;
}

/// <summary>
/// Runs the capability checks and keeps the last finding of each (doc 74 section 8). A check that throws is recorded as
/// <see cref="CheckOutcome.NotRun"/>, never skipped and never counted clean. A drift is audited as <c>capability.drift.detected</c> by
/// <c>system:resource-ledger</c> when it first appears or changes, not on every run.
/// </summary>
public sealed class CapabilityService(IEnumerable<ICapabilityCheck> checks, IAuditLog? audit = null, TimeProvider? clock = null)
{
    private readonly IReadOnlyList<ICapabilityCheck> _checks = [.. checks];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly LedgerAudit _audit = new(audit, clock ?? TimeProvider.System);
    private readonly ConcurrentDictionary<(string CheckId, string Subject), CapabilityFinding> _last = new();

    /// <summary>The last finding of every check that has run, ordered by id.</summary>
    public IReadOnlyList<CapabilityFinding> Findings() =>
        [.. _last.Values.OrderBy(f => f.CheckId, StringComparer.Ordinal).ThenBy(f => f.Subject, StringComparer.Ordinal)];

    /// <summary>Findings that are not clean: drifted or not run.</summary>
    public IReadOnlyList<CapabilityFinding> Unclean() => [.. Findings().Where(f => f.Outcome != CheckOutcome.Clean)];

    /// <summary>Runs every check once and returns the findings of this run.</summary>
    public async Task<IReadOnlyList<CapabilityFinding>> RunAsync(CancellationToken ct)
    {
        var context = new CapabilityContext(_clock.GetUtcNow());
        var results = new List<CapabilityFinding>();
        foreach (var check in _checks)
        {
            ct.ThrowIfCancellationRequested();
            CapabilityFinding? finding;
            try
            {
                finding = await check.RunAsync(context, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                finding = new CapabilityFinding(check.CheckId, "-", "-", "-", CheckOutcome.NotRun, "The check threw " + ex.GetType().Name + ".");
            }

            if (finding is null)
            {
                foreach (var stale in _last.Keys.Where(k => k.CheckId == check.CheckId))
                {
                    _ = _last.TryRemove(stale, out _);
                }

                continue;
            }

            results.Add(finding);
            var key = (finding.CheckId, finding.Subject);
            var previous = _last.TryGetValue(key, out var p) ? p : null;
            _last[key] = finding;
            if (finding.Outcome == CheckOutcome.Drifted && (previous is null || previous.Outcome != CheckOutcome.Drifted || previous.ActualPath != finding.ActualPath))
            {
                await _audit.WriteAsync(
                    new PendingAudit(LedgerAudit.SystemActor, LedgerAuditKinds.CapabilityDriftDetected, w =>
                    {
                        w.WriteString("check_id", finding.CheckId);
                        w.WriteString("subject", finding.Subject);
                        w.WriteString("expected", finding.ExpectedPath);
                        w.WriteString("actual", finding.ActualPath);
                    }),
                    ct).ConfigureAwait(false);
            }
        }

        return results;
    }
}

/// <summary>A check that compares a path a component reported with the expected one. Nothing reported means NotRun.</summary>
public sealed class ReportedPathCheck(string checkId, string subject, string expectedPath, ActualPathRegistry registry) : ICapabilityCheck
{
    /// <inheritdoc />
    public string CheckId => checkId;

    /// <inheritdoc />
    public Task<CapabilityFinding?> RunAsync(CapabilityContext context, CancellationToken ct)
    {
        var actual = registry.Get(checkId, subject);
        CapabilityFinding finding = actual is null
            ? new(checkId, subject, expectedPath, "unreported", CheckOutcome.NotRun, "The component has not reported its path.")
            : new(checkId, subject, expectedPath, actual,
                string.Equals(actual, expectedPath, StringComparison.OrdinalIgnoreCase) ? CheckOutcome.Clean : CheckOutcome.Drifted,
                string.Equals(actual, expectedPath, StringComparison.OrdinalIgnoreCase) ? "As expected." : "The component runs on a different path than expected.");
        return Task.FromResult<CapabilityFinding?>(finding);
    }
}

/// <summary><c>runtime.dotnet_version</c>: the host runs on .NET 11 or 12 (the supported set).</summary>
public sealed class DotnetVersionCheck(Func<int>? majorVersion = null) : ICapabilityCheck
{
    private readonly Func<int> _major = majorVersion ?? (() => Environment.Version.Major);

    /// <inheritdoc />
    public string CheckId => "runtime.dotnet_version";

    /// <inheritdoc />
    public Task<CapabilityFinding?> RunAsync(CapabilityContext context, CancellationToken ct)
    {
        var major = _major();
        var clean = major is 11 or 12;
        return Task.FromResult<CapabilityFinding?>(new CapabilityFinding(
            CheckId, "host", "net11 or net12", "net" + major, clean ? CheckOutcome.Clean : CheckOutcome.Drifted,
            clean ? "Supported runtime." : "The runtime is outside the supported set."));
    }
}

/// <summary><c>vm.virtualization</c>: when the host reports hardware virtualization, it must also be usable.</summary>
public sealed class VirtualizationCheck(IHardwareProfileReader? profiles = null) : ICapabilityCheck
{
    /// <inheritdoc />
    public string CheckId => "vm.virtualization";

    /// <inheritdoc />
    public async Task<CapabilityFinding?> RunAsync(CapabilityContext context, CancellationToken ct)
    {
        var profile = profiles is null ? null : await profiles.CurrentAsync(IHardwareProfileReader.ServerDeviceId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return new CapabilityFinding(CheckId, "host", "usable", "unknown", CheckOutcome.NotRun, "No hardware profile yet.");
        }

        if (!profile.IsTrue(HardwareFacts.VirtualizationKey, HardwareFacts.HardwareVirtualization))
        {
            return null;
        }

        var usable = profile.IsTrue(HardwareFacts.VirtualizationKey, HardwareFacts.Usable);
        return new CapabilityFinding(CheckId, "host", "usable", usable ? "usable" : "present but not usable", usable ? CheckOutcome.Clean : CheckOutcome.Drifted,
            usable ? "Virtualization is usable." : "The CPU supports virtualization but it is not usable (disabled in firmware or taken by another hypervisor).");
    }
}

/// <summary><c>npu.driver</c>: an NPU that was detected should report a driver version.</summary>
public sealed class NpuDriverCheck(IHardwareProfileReader? profiles = null) : ICapabilityCheck
{
    /// <inheritdoc />
    public string CheckId => "npu.driver";

    /// <inheritdoc />
    public async Task<CapabilityFinding?> RunAsync(CapabilityContext context, CancellationToken ct)
    {
        var profile = profiles is null ? null : await profiles.CurrentAsync(IHardwareProfileReader.ServerDeviceId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return new CapabilityFinding(CheckId, "host", "driver loaded", "unknown", CheckOutcome.NotRun, "No hardware profile yet.");
        }

        var npus = profile.Devices(FacetKind.Npu);
        if (npus.Count == 0)
        {
            return null;
        }

        var missing = npus.Where(d => string.IsNullOrEmpty(profile.Get(d, HardwareFacts.DriverVersion))).ToList();
        return missing.Count == 0
            ? new CapabilityFinding(CheckId, "host", "driver loaded", "driver loaded", CheckOutcome.Clean, "Every NPU reports a driver.")
            : new CapabilityFinding(CheckId, "host", "driver loaded", "no driver", CheckOutcome.Drifted, missing.Count + " NPU(s) detected without a driver version.");
    }
}
