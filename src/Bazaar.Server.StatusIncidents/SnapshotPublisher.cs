using System.Security.Cryptography;
using System.Text;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.StatusIncidents;

/// <summary>How a publish ended.</summary>
public enum PublishOutcome
{
    /// <summary>Rendered and offered to every enabled sink (a failing sink is listed in <see cref="PublishReport.Sinks"/>).</summary>
    Published,

    /// <summary>The module is off.</summary>
    Disabled,

    /// <summary>The linter blocked some public text, or could not load its deny sets. Nothing went out.</summary>
    LintBlocked,

    /// <summary>The rendered JSON broke the closed schema. Nothing went out.</summary>
    SchemaViolation,

    /// <summary>Signing is on and the signer is not available. Nothing went out.</summary>
    SigningUnavailable,
}

/// <summary>What one sink did in a publish.</summary>
public sealed record SinkReport(string SinkId, bool Attempted, bool Succeeded, string? ErrorCode);

/// <summary>The report of a publish.</summary>
public sealed record PublishReport(PublishOutcome Outcome, SnapshotBundle? Bundle, IReadOnlyList<SinkReport> Sinks, IReadOnlyList<string> Rules)
{
    internal static PublishReport Failed(PublishOutcome outcome, IReadOnlyList<string>? rules = null) => new(outcome, null, [], rules ?? []);
}

/// <summary>
/// Builds, lints, validates, signs, renders and fans a snapshot out to the enabled sinks (doc 77 section 7). Every step fails closed: a
/// lint, schema or signing failure sends nothing. Each sink has its own breaker and freshness, and a failing sink never blocks
/// another. The linter runs again here on every public string, whatever the authoring step did (doc 77 section 5, layer 2).
/// </summary>
public sealed class SnapshotPublisher(
    SnapshotBuilder builder,
    IPublicTextLinter linter,
    ISnapshotSigner signer,
    IEnumerable<IStatusSink> sinks,
    IStatusSnapshotStore snapshotStore,
    IStatusOptionsProvider options,
    StatusAudit audit,
    TimeProvider clock,
    StatusLocalCache? cache = null)
{
    private static readonly Principal _publisher = Principal.System("status-snapshot");
    private readonly Dictionary<string, SinkBreaker> _breakers = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>
    /// Checks, before any state changes, that a publish could go out: the module is on and, with signing on, the signer answers.
    /// Returns null when it could, else the outcome that would refuse it (doc 77 section 14, fail closed).
    /// </summary>
    public async ValueTask<PublishOutcome?> PreflightAsync(CancellationToken ct)
    {
        var opts = options.Current;
        if (!opts.Enabled)
        {
            return PublishOutcome.Disabled;
        }

        if (!opts.SignEnabled)
        {
            return null;
        }

        try
        {
            await signer.PublicKeyDocumentAsync(ct).ConfigureAwait(false);
            return null;
        }
        catch (SigningUnavailableException)
        {
            return PublishOutcome.SigningUnavailable;
        }
    }

    /// <summary>Builds the snapshot from the stores and publishes it (the heartbeat does exactly this every interval).</summary>
    public async ValueTask<PublishReport> PublishAsync(CancellationToken ct)
    {
        if (!options.Current.Enabled)
        {
            return PublishReport.Failed(PublishOutcome.Disabled);
        }

        var (snapshot, history) = await builder.BuildAsync(ct).ConfigureAwait(false);
        return await PublishSnapshotAsync(snapshot, history, ct).ConfigureAwait(false);
    }

    /// <summary>Lints, validates, signs, renders and fans out an already built snapshot (also the entry point of the offline path).</summary>
    public async ValueTask<PublishReport> PublishSnapshotAsync(PublicSnapshot snapshot, IReadOnlyList<PublicIncident> history, CancellationToken ct)
    {
        var opts = options.Current;
        if (!opts.Enabled)
        {
            return PublishReport.Failed(PublishOutcome.Disabled);
        }

        var rules = await LintAsync(snapshot, history, ct).ConfigureAwait(false);
        if (rules.Count > 0)
        {
            await audit.AppendAsync(StatusAuditKinds.LintBlocked, _publisher, new Dictionary<string, string>
            {
                ["stage"] = "publish",
                ["rules"] = string.Join(",", rules),
            }, ct).ConfigureAwait(false);
            return PublishReport.Failed(PublishOutcome.LintBlocked, rules);
        }

        var json = SnapshotJson.Write(snapshot);
        if (SnapshotJson.Validate(json).Count > 0)
        {
            return PublishReport.Failed(PublishOutcome.SchemaViolation);
        }

        SnapshotSignature? signature = null;
        ReadOnlyMemory<byte> keyDocument = default;
        if (opts.SignEnabled)
        {
            try
            {
                signature = await signer.SignAsync(json, ct).ConfigureAwait(false);
                keyDocument = await signer.PublicKeyDocumentAsync(ct).ConfigureAwait(false);
            }
            catch (SigningUnavailableException)
            {
                return PublishReport.Failed(PublishOutcome.SigningUnavailable);
            }
        }

        var bundle = SnapshotRenderer.Render(snapshot, history, Guid.NewGuid().ToString("D"), signature, keyDocument);
        var contentHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(bundle.Files.Select(f => f.Sha256)))));
        await snapshotStore.SaveSnapshotAsync(
            new SnapshotRecord(Guid.Parse(bundle.BundleId), bundle.GeneratedAt, bundle.ValidUntil, contentHash, signature?.Signature), ct).ConfigureAwait(false);

        if (cache is not null)
        {
            await cache.SaveBundleAsync(bundle, ct).ConfigureAwait(false);
        }

        var reports = new List<SinkReport>();
        foreach (var sink in sinks.Where(s => opts.EnabledSinks.Contains(s.Id)))
        {
            reports.Add(await FanOutAsync(sink, bundle, ct).ConfigureAwait(false));
        }

        return new PublishReport(PublishOutcome.Published, bundle, reports, []);
    }

    /// <summary>Lints every public string of the snapshot. Returns the broken rule names, sorted; empty means clean.</summary>
    public async ValueTask<IReadOnlyList<string>> LintAsync(PublicSnapshot snapshot, IReadOnlyList<PublicIncident> history, CancellationToken ct)
    {
        var texts = new List<string> { snapshot.Title };
        if (!string.IsNullOrEmpty(snapshot.Footer))
        {
            texts.Add(snapshot.Footer);
        }

        texts.AddRange(snapshot.Components.SelectMany(c => c.Reason is null ? [c.Id, c.Name] : new[] { c.Id, c.Name, c.Reason }));
        foreach (var incident in snapshot.Incidents.Concat(history))
        {
            texts.Add(incident.Title);
            texts.AddRange(incident.ComponentIds);
            texts.AddRange(incident.Updates.Where(u => !u.Redacted).Select(u => u.Message));
        }

        texts.AddRange(snapshot.Maintenance.SelectMany(m => new[] { m.Title }.Concat(m.ComponentIds)));

        var rules = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var text in texts.Distinct(StringComparer.Ordinal))
        {
            var result = await linter.LintAsync(text, ct).ConfigureAwait(false);
            foreach (var violation in result.Violations)
            {
                rules.Add(violation.Rule);
            }

            if (!result.Passed && result.Violations.Count == 0)
            {
                rules.Add(LintRules.DenySetUnavailable);
            }
        }

        return [.. rules];
    }

    private async ValueTask<SinkReport> FanOutAsync(IStatusSink sink, SnapshotBundle bundle, CancellationToken ct)
    {
        SinkBreaker breaker;
        lock (_gate)
        {
            if (!_breakers.TryGetValue(sink.Id, out breaker!))
            {
                breaker = _breakers[sink.Id] = new SinkBreaker(clock);
            }
        }

        if (!breaker.TryAcquire())
        {
            return new SinkReport(sink.Id, false, false, "breaker-open");
        }

        string? error = null;
        try
        {
            var result = await sink.PublishAsync(bundle, ct).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                error = result.ErrorCode ?? "failed";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            error = "exception";
        }

        var previous = await snapshotStore.GetSinkStateAsync(sink.Id, ct).ConfigureAwait(false);
        if (error is null)
        {
            breaker.RecordSuccess();
            await snapshotStore.SaveSinkStateAsync(
                new SinkState(sink.Id, Guid.Parse(bundle.BundleId), clock.GetUtcNow(), 0, null), ct).ConfigureAwait(false);
            await audit.AppendAsync(StatusAuditKinds.SinkPublish, _publisher, new Dictionary<string, string>
            {
                ["sink"] = sink.Id,
                ["bundle"] = bundle.BundleId,
                ["retainsHistory"] = sink.Capabilities.RetainsHistory ? "true" : "false",
            }, ct).ConfigureAwait(false);
            return new SinkReport(sink.Id, true, true, null);
        }

        breaker.RecordFailure();
        await snapshotStore.SaveSinkStateAsync(
            new SinkState(sink.Id, previous?.LastBundle, previous?.LastSuccessAt, breaker.ConsecutiveFailures, error), ct).ConfigureAwait(false);
        await audit.AppendAsync(StatusAuditKinds.SinkFailed, _publisher, new Dictionary<string, string>
        {
            ["sink"] = sink.Id,
            ["code"] = error,
        }, ct).ConfigureAwait(false);
        return new SinkReport(sink.Id, true, false, error);
    }
}
